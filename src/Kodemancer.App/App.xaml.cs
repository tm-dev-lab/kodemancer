using System.Globalization;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;

namespace Kodemancer.App;

/// <summary>
/// M3-05: parses the command line (a folder to open, the test harness's options), loads the preferences and opens the
/// shell window. An unhandled error is written to <c>crash.txt</c> in the app's data folder (the harness prints it) and
/// is never swallowed: the process still ends as WinUI decides.
/// </summary>
public partial class App : Application
{
    private ShellWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => CrashLog.Write("xaml", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write("appdomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => CrashLog.Write("task", e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // M3-22h: a click on a notification after the app closed starts it with Windows' own activation switch; it starts as if
        // it had none (the notification's page needs the project the closed window had open).
        var parsed = LaunchOptions.Parse(Environment.GetCommandLineArgs().Skip(1)
            .Where(a => !a.StartsWith("----AppNotificationActivated", StringComparison.Ordinal)).ToArray());
        // A bad option starts the app as if it had none; the error is logged for whoever passed it (the harness).
        var options = parsed.IsSuccess ? parsed.Value : LaunchOptions.Default;
        CrashLog.Directory = AppData.Directory(options.DataDir);
        if (!parsed.IsSuccess)
            CrashLog.Write("arguments", new ArgumentException(parsed.Error.ToString()));
        _window = new ShellWindow(options);
        _window.Activate();
    }
}

/// <summary>Writes unexpected errors next to the app's data (never into a project), one file, appended.</summary>
internal static class CrashLog
{
    public static string Directory { get; set; } = AppData.Directory(null);

    public static void Write(string source, Exception? ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.AppendAllText(Path.Combine(Directory, "crash.txt"),
                string.Create(CultureInfo.InvariantCulture, $"[{DateTimeOffset.Now:O}] {source}: {ex}{Environment.NewLine}"));
        }
        catch (IOException)
        {
            // Nowhere left to write: the error itself still reaches WinUI's handling.
        }
        catch (UnauthorizedAccessException)
        {
            // Same: the log is best effort, the exception is not swallowed by it.
        }
    }
}
