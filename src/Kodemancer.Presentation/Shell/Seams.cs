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
