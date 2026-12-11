namespace Kodemancer.Presentation.Shell;

/// <summary>Where a key acts.</summary>
public enum KeyScope
{
    /// <summary>On every page, unless a dialog is open (then only Esc and the Pause act).</summary>
    Anywhere,

    /// <summary>On the Board's lane, with focus on a card.</summary>
    Board,

    /// <summary>Inside an open panel, flyout or dialog.</summary>
    Panel,

    /// <summary>An access key: shown while Alt is held, pressed after it.</summary>
    AccessKey,
}

/// <summary>One row of the keymap: the keys as the S11 frame writes them, what they do, and where.</summary>
public sealed record KeyBinding(string Keys, string Action, KeyScope Scope);

/// <summary>
/// M3-16: the keymap as data (approved frame <c>slice/11-keymap.png</c>, S11), so the app, its documentation
/// (<c>docs/design/keymap.md</c>) and the tests read one list. Key names are keyboard labels, not sentences; the actions
/// are the documentation's words (the app shows no keymap screen). The access keys are the letters S11 gives to the
/// actions that still exist after the Simple first frames: Allow (A), For this try (R, S11's "For this run"), Always (W),
/// Don't allow (D, S11's "Deny"), New feature (N) and Settings (S). S11's "Open plan" (O) and "Move up" (U) have no single
/// button left to carry them (Open is per queue row; Move up was dropped), so they are not bound.
/// </summary>
public static class KeymapText
{
    public const string AllowKey = "A";
    public const string ForThisTryKey = "R";
    public const string AlwaysKey = "W";
    public const string DontAllowKey = "D";
    public const string NewFeatureKey = "N";
    public const string SettingsKey = "S";

    public static IReadOnlyList<KeyBinding> All { get; } =
    [
        new("Ctrl+O", "Open project", KeyScope.Anywhere),
        new("Ctrl+1", "Conversation", KeyScope.Anywhere),
        new("Ctrl+2", "Board", KeyScope.Anywhere),
        new("Ctrl+3", "Review", KeyScope.Anywhere),
        new("Ctrl+4", "Needs you: focus the first waiting item", KeyScope.Anywhere),
        new("Ctrl+,", "Settings", KeyScope.Anywhere),
        new("Ctrl+N", "New feature", KeyScope.Anywhere),
        new("F6 / Shift+F6", "Next or previous region: title bar, navigation, page", KeyScope.Anywhere),
        new("Alt+Left", "Back", KeyScope.Anywhere),
        new("Ctrl+Shift+P", "Pause or resume all work (also while a dialog is open)", KeyScope.Anywhere),
        new("Tab / Shift+Tab", "Next or previous element in reading order", KeyScope.Anywhere),
        new("Left / Right", "Card in the previous or next column", KeyScope.Board),
        new("Up / Down", "Previous or next card in the column", KeyScope.Board),
        new("Home / End", "First or last card", KeyScope.Board),
        new("Enter / Space", "Open the card in Review (a card with a review)", KeyScope.Board),
        new("Esc", "Close; focus goes back where it was", KeyScope.Panel),
        new("Enter", "Primary action of the focused panel", KeyScope.Panel),
        new("Ctrl+Enter", "Start planning (New feature)", KeyScope.Panel),
        new("Space", "Press the focused button", KeyScope.Panel),
        new("Alt, " + AllowKey, "Allow (a command the AI wants to run)", KeyScope.AccessKey),
        new("Alt, " + DontAllowKey, "Don't allow", KeyScope.AccessKey),
        new("Alt, " + ForThisTryKey, "For this try (in More choices)", KeyScope.AccessKey),
        new("Alt, " + AlwaysKey, "Always (in More choices)", KeyScope.AccessKey),
        new("Alt, " + NewFeatureKey, "New feature (Board)", KeyScope.AccessKey),
        new("Alt, " + SettingsKey, "Settings", KeyScope.AccessKey),
    ];
}
