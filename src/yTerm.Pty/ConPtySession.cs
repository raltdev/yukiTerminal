using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using YTerm.Pty.Native;

namespace YTerm.Pty;

/// <summary>
/// Manages a native Windows ConPTY pseudo-console and attached shell process
/// with asynchronous I/O and live resizing.
/// </summary>
public sealed class ConPtySession : IDisposable
{
    private readonly Lock _stateLock = new();
    private readonly CancellationTokenSource _cts = new();

    private nint _hPC;
    private nint _hProcess;
    private nint _hThread;

    private SafeFileHandle? _inputWriteHandle;
    private SafeFileHandle? _outputReadHandle;
    private FileStream? _writerStream;
    private FileStream? _readerStream;

    private Task? _readLoopTask;
    private Task? _waitExitTask;
    private bool _disposed;
    private int _exitedFlag;

    public int ProcessId { get; private set; }
    public bool IsRunning => _exitedFlag == 0 && !_disposed;

    public event Action<byte[]>? OutputReceived;
    public event Action<int>? ProcessExited;

    public static ConPtySession Start(
        string commandLine,
        short columns,
        short rows,
        string? workingDirectory = null,
        Action<byte[]>? onOutput = null,
        Action<int>? onExited = null)
    {
        var session = new ConPtySession();
        if (onOutput is not null)
        {
            session.OutputReceived += onOutput;
        }
        if (onExited is not null)
        {
            session.ProcessExited += onExited;
        }

        try
        {
            session.Initialize(commandLine, columns, rows, workingDirectory);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private void Initialize(string commandLine, short columns, short rows, string? workingDirectory)
    {
        var sa = new ConPtyNative.SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<ConPtyNative.SECURITY_ATTRIBUTES>(),
            bInheritHandle = false,
        };

        if (!ConPtyNative.CreatePipe(out var inputReadSide, out _inputWriteHandle, ref sa, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create ConPTY input pipe.");
        }

        if (!ConPtyNative.CreatePipe(out _outputReadHandle, out var outputWriteSide, ref sa, 0))
        {
            inputReadSide.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create ConPTY output pipe.");
        }

        try
        {
            var size = new ConPtyNative.COORD(Math.Max((short)2, columns), Math.Max((short)1, rows));
            int hr = ConPtyNative.CreatePseudoConsole(size, inputReadSide, outputWriteSide, 0, out _hPC);
            if (hr != 0)
            {
                throw new Win32Exception(hr, $"CreatePseudoConsole failed with HRESULT 0x{hr:X8}.");
            }
        }
        finally
        {
            // ConPTY owns its duplicated pipe ends; closing ours ensures EOF when ConPTY closes.
            inputReadSide.Dispose();
            outputWriteSide.Dispose();
        }

        _writerStream = new FileStream(_inputWriteHandle, FileAccess.Write, bufferSize: 4096, isAsync: false);
        _readerStream = new FileStream(_outputReadHandle, FileAccess.Read, bufferSize: 8192, isAsync: false);

        // Start draining the output pipe before spawning the child so ultra-short-lived processes
        // (e.g. `cmd.exe /c echo ...`) cannot exit before ReadLoop is actively reading.
        _readLoopTask = Task.Factory.StartNew(
            ReadLoop,
            _cts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        SpawnProcess(commandLine, workingDirectory);

        _waitExitTask = Task.Factory.StartNew(
            WaitForExitLoop,
            _cts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private void SpawnProcess(string commandLine, string? workingDirectory)
    {
        nint attrListSize = 0;
        ConPtyNative.InitializeProcThreadAttributeList(nint.Zero, 1, 0, ref attrListSize);
        nint attrList = Marshal.AllocHGlobal(attrListSize);
        bool attrListInitialized = false;

        try
        {
            if (!ConPtyNative.InitializeProcThreadAttributeList(attrList, 1, 0, ref attrListSize))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed.");
            }
            attrListInitialized = true;

            if (!ConPtyNative.UpdateProcThreadAttribute(
                    attrList,
                    0,
                    (nint)ConPtyNative.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                    _hPC,
                    (nint)nint.Size,
                    nint.Zero,
                    nint.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute failed.");
            }

            var startupInfo = new ConPtyNative.STARTUPINFOEXW
            {
                StartupInfo = new ConPtyNative.STARTUPINFOW
                {
                    cb = Marshal.SizeOf<ConPtyNative.STARTUPINFOEXW>(),
                    dwFlags = ConPtyNative.STARTF_USESTDHANDLES,
                    hStdInput = nint.Zero,
                    hStdOutput = nint.Zero,
                    hStdError = nint.Zero,
                },
                lpAttributeList = attrList,
            };

            string? cwd = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : workingDirectory;

            if (!ConPtyNative.CreateProcessW(
                    lpApplicationName: null,
                    lpCommandLine: commandLine,
                    lpProcessAttributes: nint.Zero,
                    lpThreadAttributes: nint.Zero,
                    bInheritHandles: false,
                    dwCreationFlags: ConPtyNative.EXTENDED_STARTUPINFO_PRESENT,
                    lpEnvironment: nint.Zero,
                    lpCurrentDirectory: cwd,
                    ref startupInfo,
                    out var procInfo))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateProcessW failed for '{commandLine}'.");
            }

            _hProcess = procInfo.hProcess;
            _hThread = procInfo.hThread;
            ProcessId = procInfo.dwProcessId;
        }
        finally
        {
            if (attrListInitialized)
            {
                ConPtyNative.DeleteProcThreadAttributeList(attrList);
            }
            Marshal.FreeHGlobal(attrList);
        }
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[8192];
        var reader = _readerStream;
        if (reader is null)
        {
            return;
        }

        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int read = reader.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }

                byte[] chunk = new byte[read];
                Buffer.BlockCopy(buffer, 0, chunk, 0, read);
                OutputReceived?.Invoke(chunk);
            }
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown
        }
        catch (IOException)
        {
            // Pipe closed on exit
        }
    }

    private void WaitForExitLoop()
    {
        nint hProcess = _hProcess;
        if (hProcess == nint.Zero)
        {
            return;
        }

        ConPtyNative.WaitForSingleObject(hProcess, ConPtyNative.INFINITE);

        uint exitCode = 0;
        ConPtyNative.GetExitCodeProcess(hProcess, out exitCode);

        // Closing the pseudo console flushes final output and signals EOF to ReadLoop.
        ClosePseudoConsoleHandle();

        try
        {
            _readLoopTask?.Wait(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Best-effort drain
        }

        if (Interlocked.Exchange(ref _exitedFlag, 1) == 0)
        {
            ProcessExited?.Invoke(unchecked((int)exitCode));
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || _disposed)
        {
            return;
        }

        lock (_stateLock)
        {
            if (_disposed || _writerStream is null)
            {
                return;
            }

            try
            {
                _writerStream.Write(data);
                _writerStream.Flush();
            }
            catch (IOException)
            {
                // Child process already exited.
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void Write(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        Write(Encoding.UTF8.GetBytes(text));
    }

    public Task WriteAsync(string text)
        => Task.Run(() => Write(text));

    public void Resize(short columns, short rows)
    {
        lock (_stateLock)
        {
            if (_disposed || _hPC == nint.Zero)
            {
                return;
            }

            var size = new ConPtyNative.COORD(Math.Max((short)2, columns), Math.Max((short)1, rows));
            ConPtyNative.ResizePseudoConsole(_hPC, size);
        }
    }

    private void ClosePseudoConsoleHandle()
    {
        nint hpc;
        lock (_stateLock)
        {
            hpc = _hPC;
            _hPC = nint.Zero;
        }

        if (hpc != nint.Zero)
        {
            ConPtyNative.ClosePseudoConsole(hpc);
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }

        _cts.Cancel();

        if (_hProcess != nint.Zero && _exitedFlag == 0)
        {
            ConPtyNative.TerminateProcess(_hProcess, 0);
        }

        ClosePseudoConsoleHandle();

        try { _writerStream?.Dispose(); } catch { }
        try { _readerStream?.Dispose(); } catch { }
        try { _inputWriteHandle?.Dispose(); } catch { }
        try { _outputReadHandle?.Dispose(); } catch { }

        if (_hThread != nint.Zero)
        {
            ConPtyNative.CloseHandle(_hThread);
            _hThread = nint.Zero;
        }

        if (_hProcess != nint.Zero)
        {
            ConPtyNative.CloseHandle(_hProcess);
            _hProcess = nint.Zero;
        }

        _cts.Dispose();
    }
}
