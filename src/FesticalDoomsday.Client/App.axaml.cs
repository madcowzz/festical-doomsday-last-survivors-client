using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FesticalDoomsday.Client.Views;

namespace FesticalDoomsday.Client;

/// <summary>The Avalonia application: it owns the palette, the styles and the window.</summary>
public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // A layout exception (a virtualizing panel arranging against an invalid
        // rectangle during a log flood, for instance) used to escape into the
        // native window procedure and terminate the process. Record it and keep
        // the window alive: the next layout pass lays out again.
        Dispatcher.UIThread.UnhandledException += (_, eventArgs) =>
        {
            Program.WriteCrash(eventArgs.Exception, "Dispatcher.UnhandledException");
            if (eventArgs.Exception is InvalidOperationException or ArgumentException)
                eventArgs.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = new MainWindow();
            desktop.MainWindow = mainWindow;

            if (OperatingSystem.IsWindows() && !Program.IsWebView2RuntimeInstalled())
            {
                mainWindow.Opened += async (_, _) =>
                {
                    var forceInstall = Environment.GetCommandLineArgs().Any(arg =>
                        string.Equals(arg, "--install-webview2", StringComparison.OrdinalIgnoreCase));
                    var installWindow = new WebView2InstallWindow(forceInstall);
                    await installWindow.ShowDialog(mainWindow);
                };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
