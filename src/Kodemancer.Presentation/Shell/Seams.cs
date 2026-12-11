namespace Kodemancer.Presentation.Shell;

/// <summary>The system folder picker. Null when the user cancels. Never opened by the UI tests (it is a modal system window).</summary>
public interface IFolderPicker
{
    Task<string?> PickFolderAsync();
}

/// <summary>Puts text on the clipboard (the Copy buttons; the text is never changed).</summary>
public interface IClipboard
{
    void SetText(string text);
}

/// <summary>Opens a folder in File Explorer ("Open the state folder").</summary>
public interface ILauncher
{
    void OpenFolder(string path);

    /// <summary>M3-10: opens a file in its default Windows app ("Change the task" opens the task file); the folder by default.</summary>
    void OpenFile(string path) => OpenFolder(Path.GetDirectoryName(path) ?? path);
}

/// <summary>How many model connections are configured (S1 step 1). M3-15 adds the tested-green check.</summary>
public interface IModelConnections
{
    int Count();
}

/// <summary>M3-11: how "Open administrator terminal" ended.</summary>
public enum AdminTerminalOutcome
{
    /// <summary>The user allowed it and the window opened.</summary>
    Opened,

    /// <summary>The user said No to Windows' prompt (<c>ERROR_CANCELLED</c>): a quiet no-op.</summary>
    Cancelled,

    /// <summary>Windows could not start it; <see cref="AdminTerminalResult.Error"/> says why.</summary>
    Failed,
}

/// <summary>M3-11: the outcome, with the coded error of a failure (<c>admin_terminal_failed</c>).</summary>
public sealed record AdminTerminalResult(AdminTerminalOutcome Outcome, PresentationError? Error = null)
{
    public static AdminTerminalResult Opened { get; } = new(AdminTerminalOutcome.Opened);

    public static AdminTerminalResult Cancelled { get; } = new(AdminTerminalOutcome.Cancelled);

    public static AdminTerminalResult Failed(string detail) => new(AdminTerminalOutcome.Failed, new PresentationError(AdminTerminalCodes.Failed, detail));
}

/// <summary>Stable codes of the administrator terminal.</summary>
public static class AdminTerminalCodes
{
    public const string Failed = "admin_terminal_failed";
}

/// <summary>
/// M3-11: opens Windows PowerShell 5.1 as administrator through Windows' own prompt, with the guidance-only bootstrap
/// (<see cref="Kodemancer.Hosting.AdminTerminalBootstrap"/>). It is given no command: the app never types or runs one, and the
/// app process never elevates. Tests and UI scenes use a fake (nothing opens and nothing asks).
/// </summary>
public interface IAdminTerminal
{
    AdminTerminalResult Open();
}

/// <summary>The default where no terminal can open (Linux, the view-model tests): a failure in words, nothing started.</summary>
public sealed class NoAdminTerminal : IAdminTerminal
{
    public static NoAdminTerminal Instance { get; } = new();

    public AdminTerminalResult Open() => AdminTerminalResult.Failed("no administrator terminal on this system");
}
