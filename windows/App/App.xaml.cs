using Microsoft.UI.Xaml;

namespace Squeeze7z;

public partial class App : Application
{
    private Window? window;

    public App()
    {
        UnhandledException += (_, e) =>
        {
            Program.LogCrash(e.Exception is { } error ? error : e.Message);
            if (Program.Options.Screenshot is not null) Environment.Exit(3);
        };
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
        window.Activate();
    }
}
