using System.Runtime.InteropServices;
using Avalonia;
using Microsoft.Win32;

namespace FesticalDoomsday.Client;

internal static class Program
{
    private static bool _diagnosticLoggingEnabled;

    [STAThread]
    public static void Main(string[] args)
    {
        var crashLoggingEnabled = args.Any(arg =>
            string.Equals(arg, "--crash-log", StringComparison.OrdinalIgnoreCase));
        _diagnosticLoggingEnabled = crashLoggingEnabled;

        ConfigureWerLocalDumps();

        WriteDiagnostic("Startup", $"args={string.Join(" ", args)}; pid={Environment.ProcessId}; os={RuntimeInformation.OSDescription}; arch={RuntimeInformation.OSArchitecture}; framework={RuntimeInformation.FrameworkDescription}; process={Environment.ProcessPath}; base={AppContext.BaseDirectory}");
        WriteWebViewDiagnostics();

        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            WriteCrash(eventArgs.ExceptionObject as Exception,
                "AppDomain.CurrentDomain.UnhandledException");
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            WriteCrash(eventArgs.Exception, "TaskScheduler.UnobservedTaskException");
            eventArgs.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            WriteDiagnostic("ProcessExit", "Application process exiting.");

        var lifetimeArgs = args
            .Where(arg => !string.Equals(arg, "--crash-log", StringComparison.OrdinalIgnoreCase)
                       && !string.Equals(arg, "--json-log", StringComparison.OrdinalIgnoreCase)
                       && !arg.StartsWith("--json-log=", StringComparison.OrdinalIgnoreCase)
                       && !string.Equals(arg, "--log-frames", StringComparison.OrdinalIgnoreCase)
                       && !string.Equals(arg, "--install-webview2", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(lifetimeArgs);
        }
        catch (Exception exception)
        {
            WriteCrash(exception, "Program.Main");
            throw;
        }
    }

    internal static bool IsWebView2RuntimeInstalled()
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var registryView in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, registryView);
                    using var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C42D7F9A0B}")
                                 ?? baseKey.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C42D7F9A0B}");
                    if (!string.IsNullOrWhiteSpace(key?.GetValue("pv")?.ToString()))
                        return true;
                }
                catch
                {
                }
            }
        }

        foreach (var directory in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                 })
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;

            foreach (var candidate in new[]
                     {
                         Path.Combine(directory, "Microsoft", "EdgeWebView", "Application"),
                         Path.Combine(directory, "Microsoft", "EdgeWebView2", "Application")
                     })
            {
                if (Directory.Exists(candidate) && Directory.EnumerateDirectories(candidate).Any())
                    return true;
            }
        }

        return false;
    }

    internal static void WriteDiagnostic(string source, string message)
    {
        var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {message}{Environment.NewLine}";

        if (!_diagnosticLoggingEnabled)
        {
            Console.Error.Write(text);
            return;
        }

        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath))
            {
                var directory = Path.GetDirectoryName(processPath);
                if (!string.IsNullOrEmpty(directory))
                    File.AppendAllText(Path.Combine(directory, "FesticalDoomsday-diagnostics.log"), text);
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                var diagnosticDirectory = Path.Combine(localAppData, "FesticalDoomsday");
                Directory.CreateDirectory(diagnosticDirectory);
                File.AppendAllText(Path.Combine(diagnosticDirectory, "FesticalDoomsday-diagnostics.log"), text);
            }
        }
        catch
        {
        }

        Console.Error.Write(text);
    }

    private static void WriteWebViewDiagnostics()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var productName = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                "ProductName", "")?.ToString() ?? "";
            WriteDiagnostic("WebView2", "Windows product: " + productName);

            var runtimeInstalled = IsWebView2RuntimeInstalled();
            WriteDiagnostic("WebView2", runtimeInstalled
                ? "Runtime detected."
                : "Runtime not detected through registry and application directories.");

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                var profile = Path.Combine(localAppData, "FesticalDoomsday", "WebView2");
                Directory.CreateDirectory(profile);
                Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", profile);
                WriteDiagnostic("WebView2", "UserDataFolder: " + profile);
            }

            if (productName.Contains("Server", StringComparison.OrdinalIgnoreCase))
            {
                Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
                    "--disable-gpu --disable-gpu-compositing");
                WriteDiagnostic("WebView2", "Server mode browser arguments: --disable-gpu --disable-gpu-compositing");
            }
        }
        catch (Exception exception)
        {
            WriteDiagnostic("WebView2", "Runtime detection failed: " + exception);
        }
    }

    private static void ConfigureWerLocalDumps()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
                return;

            var dumpDirectory = Path.Combine(localAppData, "FesticalDoomsday", "CrashDumps");
            Directory.CreateDirectory(dumpDirectory);

            using var dumps = Registry.CurrentUser.CreateSubKey(
                @"SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\FesticalDoomsdayClient.exe");
            dumps?.SetValue("DumpFolder", dumpDirectory, RegistryValueKind.ExpandString);
            dumps?.SetValue("DumpType", 2, RegistryValueKind.DWord);
            dumps?.SetValue("DumpCount", 10, RegistryValueKind.DWord);
        }
        catch (Exception exception)
        {
            WriteDiagnostic("WERLocalDumps", "Could not configure local crash dumps: " + exception);
        }
    }

    /// <summary>The crash log is trimmed to its newest half once it passes this size.</summary>
    private const long MaxCrashLogBytes = 512 * 1024;

    internal static void WriteCrash(Exception? exception, string source)
    {
        var message = exception?.ToString() ?? "Unknown exception";
        WriteDiagnostic(source, $"pid={Environment.ProcessId}; runtime={RuntimeInformation.FrameworkDescription}{Environment.NewLine}{message}");

        try
        {
            var processPath = Environment.ProcessPath;
            var directory = !string.IsNullOrEmpty(processPath)
                ? Path.GetDirectoryName(processPath)
                : null;
            var path = !string.IsNullOrEmpty(directory)
                ? Path.Combine(directory, "FesticalDoomsday-crash.log")
                : Path.Combine(AppContext.BaseDirectory, "FesticalDoomsday-crash.log");
            AppendCrashLog(path,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {Environment.NewLine}{message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    /// <summary>
    /// Appends one entry to the crash log. The file is otherwise unbounded, so
    /// one crashing day leaves megabytes of stack traces behind: once it passes
    /// <see cref="MaxCrashLogBytes"/> the oldest half is dropped, starting at an
    /// entry boundary so a stack trace is never cut in the middle.
    /// </summary>
    private static void AppendCrashLog(string path, string entry)
    {
        if (File.Exists(path) && new FileInfo(path).Length + entry.Length > MaxCrashLogBytes)
        {
            var keepFrom = new FileInfo(path).Length / 2;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            stream.Seek(keepFrom, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            var tail = reader.ReadToEnd();
            var boundary = tail.IndexOf('\n');
            if (boundary >= 0 && boundary + 1 < tail.Length)
                tail = tail[(boundary + 1)..];
            File.WriteAllText(path, tail);
        }

        File.AppendAllText(path, entry);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
