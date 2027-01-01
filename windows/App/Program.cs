using System.Reflection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Squeeze7z;

/// <summary>The command line of the app.</summary>
public sealed record LaunchOptions(IReadOnlyList<string> Paths, bool Start, string? Screenshot)
{
    public static LaunchOptions Parse(string[] args)
    {
        var paths = new List<string>();
        var start = false;
        string? screenshot = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--start") start = true;
            else if (args[i] == "--screenshot" && i + 1 < args.Length) screenshot = Path.GetFullPath(args[++i]);
            else if (args[i].Length > 0 && !args[i].StartsWith("--")) paths.Add(Path.GetFullPath(args[i]));
        }
        return new LaunchOptions(paths, start, screenshot);
    }
}

public static class Program
{
    public static LaunchOptions Options { get; private set; } = new([], false, null);
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Squeeze7z");
    public static string Version { get; } = (typeof(Program).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    // Setup waits for this mutex to go away before it replaces files. Held until the process ends.
    private static Mutex? alive;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--verify-update", ..]) return args.Length == 3 && VerifyFile(args[1], args[2]) ? 0 : 1;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(e.ExceptionObject);
        try
        {
            alive = new Mutex(false, "Squeeze7zApp");
            Options = LaunchOptions.Parse(args);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(parameters =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App();
            });
            GC.KeepAlive(alive);
            return Environment.ExitCode;
        }
        catch (Exception e)
        {
            LogCrash(e);
            return 3;
        }
    }

    private static bool VerifyFile(string file, string signature)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return UpdateFeed.Verify(stream, signature);
        }
        catch (Exception) { return false; }
    }

    public static void LogCrash(object error)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.AppendAllText(Path.Combine(DataFolder, "crash.log"),
                $"{DateTimeOffset.Now:O} Squeeze7z {Version}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception) { }
    }
}
