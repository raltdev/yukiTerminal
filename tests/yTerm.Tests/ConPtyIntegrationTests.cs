using System.Text;
using Xunit;
using YTerm.Core;
using YTerm.Pty;

namespace YTerm.Tests;

public sealed class ConPtyIntegrationTests
{
    [Fact]
    public async Task ConPty_ExecutesEchoCommand_AndReceivesOutput()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            string marker = $"yTerm_conpty_ok_{attempt}";
            var session = new TerminalSession(80, 24);
            var exitTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rawOutput = new StringBuilder();
            var outputLock = new Lock();

            using var pty = ConPtySession.Start(
                $"cmd.exe /c echo {marker}",
                80,
                24,
                onOutput: bytes =>
                {
                    session.FeedBytes(bytes);
                    lock (outputLock)
                    {
                        rawOutput.Append(Encoding.UTF8.GetString(bytes));
                    }
                },
                onExited: code => exitTcs.TrySetResult(code));

            Task completed = await Task.WhenAny(exitTcs.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.Same(exitTcs.Task, completed);

            int exitCode = await exitTcs.Task;
            Assert.Equal(0, exitCode);

            string screenText = ExtractAllText(session);
            string raw;
            lock (outputLock)
            {
                raw = rawOutput.ToString();
            }

            Assert.Contains(marker, screenText + raw, StringComparison.Ordinal);
        }
    }

    private static string ExtractAllText(TerminalSession session)
    {
        var sb = new StringBuilder();
        lock (session.SyncRoot)
        {
            for (int r = 0; r < session.Buffer.Rows; r++)
            {
                sb.AppendLine(session.Buffer.GetScreenLine(r).GetText());
            }
        }
        return sb.ToString();
    }
}
