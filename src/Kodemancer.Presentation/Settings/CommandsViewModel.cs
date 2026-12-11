using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting;

namespace Kodemancer.Presentation.Settings;

/// <summary>M3-15: the words of Settings › Advanced › Commands (gap2/SettingsStates D, the allowlist editor).</summary>
public static class CommandsText
{
    public const string Title = "Commands";
    public const string Intro = "Commands the AI may run in this project without asking you. A * at the end means \"with anything after it\".";

    public static string AllowedTab(int count) => "Runs without asking · " + count.ToString(CultureInfo.InvariantCulture);

    public static string DeniedTab(int count) => "Never allowed · " + count.ToString(CultureInfo.InvariantCulture);

    public const string Add = "Add";
    public const string NewCommand = "A command, like npm test *";
    public const string AddedByYou = "added by you";
    public const string BuiltIn = "built in";
    public const string Remove = "Remove";
    public const string BothLists = "If a command is on both lists, Never allowed wins.";

    public const string AnyProgramAtAll = "A wildcard in the program's name would let the AI run any program. Name the program, then the wildcard (git log *).";

    /// <summary>"This would let the AI run any program. Add the exact command instead, like node scripts/seed.mjs."</summary>
    public static string AnyProgram(string program) =>
        "This would let the AI run any program. Add the exact command instead, like " + program + " followed by the file it runs.";

    public const string AlreadyThere = "This command is already on the list.";
    public const string NotSaved = "The list could not be saved, so nothing changed.";
    public const string NeedsProject = "Commands are kept per project. Open a project to change them.";

    // gap2/StatesA, Settings error: the project's command settings are damaged.
    public const string DamagedTitle = "This project's settings file is damaged";
    public const string DamagedBody = "Until it is fixed, the AI asks before every command and nothing is saved over the file.";
    public const string OpenTheFile = "Open the file";

    // M3-36: the damaged file was set aside and the lists started again.
    public const string ResetTitle = "This project's command list was damaged";
    public const string ResetBody = "Kodemancer kept a copy of it in the same folder and kept the commands it could still read. Until you change the list, the AI asks before any command that is not on it, whatever the mode.";

    public static string NoticeTitle(bool reset) => reset ? ResetTitle : DamagedTitle;

    public static string NoticeBody(bool reset) => reset ? ResetBody : DamagedBody;

    public static string RemoveName(string command) => Remove + " " + command;
}

/// <summary>One command in a list: the pattern, where it came from, and whether the person can remove it.</summary>
public sealed record CommandRow(string Pattern, string Source, bool Removable)
{
    public string RemoveName => CommandsText.RemoveName(Pattern);
}

/// <summary>
/// M3-15 (gap2/SettingsStates D): the project's command lists, "Runs without asking" and "Never allowed", edited through Core's
/// <see cref="FilePolicyStore"/> (LTP-079 write path, written by the human only, LTP-080). A pattern that would let the AI run
/// any program (a wrapper or interpreter with <c>*</c>, the same lists LTP-072 uses for "always") is refused inline. A damaged
/// file is shown as the frame's error state and never written over. The built-in denied list is shown, not removable.
/// </summary>
public sealed partial class CommandsViewModel : ObservableObject
{
    private FilePolicyStore? _store;

    /// <summary>The settings file (for "Open the file"); null without a project or a config folder.</summary>
    [ObservableProperty]
    public partial string? File { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Rows), nameof(AllowedTab), nameof(DeniedTab))]
    public partial bool ShowDenied { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Rows), nameof(AllowedTab), nameof(DeniedTab), nameof(AllowedCount))]
    public partial IReadOnlyList<string> Allowed { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Rows), nameof(AllowedTab), nameof(DeniedTab))]
    public partial IReadOnlyList<string> Denied { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLists), nameof(ShowsNotice), nameof(NoticeTitle), nameof(NoticeBody))]
    public partial bool IsDamaged { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLists))]
    public partial bool HasProject { get; private set; }

    /// <summary>M3-36: the damaged file was copied aside and the lists started again (until the list is saved again).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNotice), nameof(NoticeTitle), nameof(NoticeBody))]
    public partial bool WasReset { get; private set; }

    public bool ShowsNotice => IsDamaged || WasReset;

    public string NoticeTitle => CommandsText.NoticeTitle(!IsDamaged && WasReset);

    public string NoticeBody => CommandsText.NoticeBody(!IsDamaged && WasReset);

    /// <summary>The tabs, the field and the rows: a project whose file can be read.</summary>
    public bool ShowsLists => HasProject && !IsDamaged;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string Entry { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? EntryError { get; private set; }

    [ObservableProperty]
    public partial bool ShowProblemDetails { get; set; }

    public int AllowedCount => Allowed.Count;

    public string AllowedTab => CommandsText.AllowedTab(Allowed.Count);

    public string DeniedTab => CommandsText.DeniedTab(Denied.Count + CommandLists.BuiltInDenied.Count);

    public IReadOnlyList<CommandRow> Rows => ShowDenied
        ? [.. Denied.Select(p => new CommandRow(p, CommandsText.AddedByYou, true)), .. CommandLists.BuiltInDenied.Select(p => new CommandRow(p, CommandsText.BuiltIn, false))]
        : [.. Allowed.Select(p => new CommandRow(p, CommandsText.AddedByYou, true))];

    /// <summary>Reads the project's lists (off the UI thread: the caller runs it on the pool and posts <see cref="Show"/>).</summary>
    internal static (string? File, PolicyLoad? Load) Read(HostContext host, string? root)
    {
        if (root is null || ProjectPolicy.FileFor(host, root) is not { } file)
            return (null, null);
        return (file, new FilePolicyStore(file).Load());
    }

    internal void Show(string? root, string? file, PolicyLoad? load)
    {
        HasProject = root is not null;
        File = file;
        _store = file is null ? null : new FilePolicyStore(file);
        WasReset = load?.ResetAfterDamage == true;
        IsDamaged = load?.Warning is not null && !WasReset;
        Allowed = IsDamaged ? [] : load?.Policy.Allowed.ToList() ?? [];
        Denied = IsDamaged ? [] : load?.Policy.Denied.ToList() ?? [];
        (Entry, EntryError) = (string.Empty, null);
    }

    partial void OnEntryChanged(string value) => EntryError = Check(value, ShowDenied ? Denied : Allowed, !ShowDenied);

    private bool CanAdd() => _store is not null && !IsDamaged && Entry.Trim().Length > 0 && Check(Entry, ShowDenied ? Denied : Allowed, !ShowDenied) is null;

    /// <summary>The inline error for <paramref name="text"/>; null when it can be added.</summary>
    public static string? Check(string text, IReadOnlyList<string> list, bool allowing)
    {
        ArgumentNullException.ThrowIfNull(list);
        var pattern = GlobPattern.NormalizeWhitespace(text ?? string.Empty);
        if (pattern.Length == 0)
            return null;
        if (list.Contains(pattern, StringComparer.Ordinal))
            return CommandsText.AlreadyThere;
        var program = pattern.Split(' ')[0];
        // LTP-072's lists: a wrapper or an interpreter with a wildcard would grant arbitrary code.
        // Review note 9: a wildcard in the program itself ("*", "py*") would match any program, interpreters included.
        if (allowing && program.Contains('*', StringComparison.Ordinal))
            return CommandsText.AnyProgramAtAll;
        if (allowing && pattern.Contains('*', StringComparison.Ordinal) && CommandLists.IsWrapperOrInterpreter(program.ToLowerInvariant()))
            return CommandsText.AnyProgram(program);
        return null;
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var pattern = GlobPattern.NormalizeWhitespace(Entry);
        if (_store is null || !CanAdd())
            return;
        Change(ShowDenied ? FilePolicyStore.DeniedField : FilePolicyStore.AllowedField, pattern, add: true);
    }

    [RelayCommand]
    private void Remove(CommandRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Removable)
            Change(ShowDenied ? FilePolicyStore.DeniedField : FilePolicyStore.AllowedField, row.Pattern, add: false);
    }

    /// <summary>The projects folder of the user's config is made on the first save (as the "always" path does).</summary>
    private static bool EnsureFolder(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // shown as "The list could not be saved"
        }
    }

    [RelayCommand]
    private void ToggleProblemDetails() => ShowProblemDetails = !ShowProblemDetails;

    private void Change(string field, string pattern, bool add)
    {
        if (_store is null || File is null)
            return;
        if ((add && !EnsureFolder(File)) || !_store.TryChange(field, pattern, add))
        {
            Show(HasProject ? string.Empty : null, File, _store.Load());
            EntryError = CommandsText.NotSaved;
            return;
        }
        var load = _store.Load();
        (Allowed, Denied) = (load.Policy.Allowed.ToList(), load.Policy.Denied.ToList());
        WasReset = load.ResetAfterDamage;
        if (add)
            Entry = string.Empty;
        EntryError = null;
    }
}
