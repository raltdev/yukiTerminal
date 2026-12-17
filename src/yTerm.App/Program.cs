using YTerm.Core.Config;

namespace YTerm.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        string configPath = ResolveConfigPath(args);
        var config = File.Exists(configPath)
            ? KittyConfigParser.LoadFromFile(configPath)
            : new TerminalConfig();

        using var window = new MainWindow(config, configPath);
        Application.Run(window);
    }

    private static string ResolveConfigPath(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] is "--config" or "-c" && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return Path.GetFullPath(args[i + 1]);
            }
        }

        string userConfig = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config",
            "yterm",
            "yterm.conf");

        if (File.Exists(userConfig))
        {
            return userConfig;
        }

        string localConfig = Path.Combine(AppContext.BaseDirectory, "config", "yterm.conf");
        if (File.Exists(localConfig))
        {
            return localConfig;
        }

        return localConfig;
    }
}
