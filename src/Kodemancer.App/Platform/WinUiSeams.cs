using System.Diagnostics;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;

namespace Kodemancer.App.Platform;

/// <summary>Posts work to the window's UI thread (feed changes arrive on a timer thread, M3-04).</summary>
internal sealed class DispatcherQueueDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        // False only while the queue shuts down (the window is closing): there is nothing left to update.
        _ = queue.TryEnqueue(() => action());
    }
}

/// <summary>The system folder picker for this window (the Windows App SDK picker works unpackaged).</summary>
internal sealed class SystemFolderPicker(Func<AppWindow> window) : IFolderPicker
{
    public async Task<string?> PickFolderAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(window().Id);
        var result = await picker.PickSingleFolderAsync();
        return result?.Path;
    }
}

/// <summary>Puts the text on the clipboard as plain text.</summary>
internal sealed class SystemClipboard : IClipboard
{
    public void SetText(string text)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }
}

/// <summary>Opens a folder in File Explorer; the path is one argument, never a shell string.</summary>
internal sealed class ExplorerLauncher : ILauncher
{
    public void OpenFolder(string path)
    {
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        start.ArgumentList.Add(path);
        try
        {
            using var process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            CrashLog.Write("explorer", ex); // nothing opened; the card still shows the file's path
        }
    }

    /// <summary>M3-10, "Change the task": the task file in the editor Windows opens it with.</summary>
    public void OpenFile(string path)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = true };
        try
        {
            using var process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            CrashLog.Write("open-file", ex); // no app for the file: its folder instead, so the file can still be found
            OpenFolder(Path.GetDirectoryName(path) ?? path);
        }
    }
}

/// <summary>
/// M3-12, Open in editor: hands a file to Windows with the verb <see cref="EditorRule"/> chose (its default app, or "edit" for
/// a file that would run as code). False when Windows could not open it; the page says so.
/// </summary>
internal sealed class ShellFileOpener : IFileOpener
{
    public bool Open(string path, OpenVerb verb)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = true, Verb = verb == OpenVerb.Edit ? "edit" : "open" };
        try
        {
            using var process = Process.Start(start);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            CrashLog.Write("open-in-editor", ex);
            return false;
        }
    }
}

/// <summary>The clock the harness pins with <c>--now</c> ("Today 14:02" in a capture); timers stay real.</summary>
internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.CreateCustomTimeZone("pinned", now.Offset, "pinned", "pinned");

    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();

    public override TimeZoneInfo LocalTimeZone => _zone;
}
