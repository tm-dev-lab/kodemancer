using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Binding;

namespace Kodemancer.Presentation.Settings;

/// <summary>
/// M3-15 (main/Settings): one AI service row: its name for people, what it is used for, its status pill and its "…" menu (Test,
/// Replace key, Show details). The key box opens under the row when a key is needed or replaced; the key itself never reaches
/// this object: the view hands it to <see cref="SaveKey"/> once and clears its box (M1-19).
/// </summary>
public sealed partial class ConnectionRowViewModel : ObservableObject
{
    private readonly ConnectionsViewModel _owner;

    internal ConnectionRowViewModel(ConnectionsViewModel owner, ConnectionConfig connection, string name, string uses, RowStatus status)
    {
        _owner = owner;
        Connection = connection;
        Name = name;
        Uses = uses;
        Status = status;
        Details = SettingsText.Details(connection.Protocol, connection.BaseUrl ?? DefaultHost(connection));
        IsKeyEntryOpen = status == RowStatus.NeedsKey;
    }

    public ConnectionConfig Connection { get; }

    public string Id => Connection.Id;

    public string Name { get; }

    /// <summary>The square's letter ("A" for Anthropic).</summary>
    public string Initial => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";

    public string Uses { get; }

    /// <summary>"Anthropic Messages · api.anthropic.com" (behind Show details: protocol and host are engine words).</summary>
    public string Details { get; }

    public string MoreName => SettingsText.MoreFor + Name;

    public bool TakesKey => Connection.KeyRef is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsWorking), nameof(IsNeedsKey), nameof(IsQuietStatus), nameof(IsFailedStatus))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    public partial RowStatus Status { get; set; }

    public string StatusText => SettingsProblems.Word(Status);

    public bool IsWorking => Status == RowStatus.Works;

    public bool IsNeedsKey => Status == RowStatus.NeedsKey;

    public bool IsFailedStatus => Status == RowStatus.DidNotWork;

    /// <summary>Key saved, No key needed, Testing…: the quiet pill.</summary>
    public bool IsQuietStatus => Status is RowStatus.KeySaved or RowStatus.NoKeyNeeded or RowStatus.Testing;

    [ObservableProperty]
    public partial bool ShowDetails { get; set; }

    /// <summary>The key box under the row: open when the service needs a key, or on Replace key.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyLead), nameof(KeyRest))]
    public partial bool IsKeyEntryOpen { get; set; }

    /// <summary>The box's sentence, around the bold name: "DeepSeek needs your key…" or "A new key for DeepSeek replaces…".</summary>
    public string KeyLead => Status == RowStatus.NeedsKey ? string.Empty : SettingsText.ReplaceKeyLead;

    public string KeyRest => Status == RowStatus.NeedsKey ? SettingsText.NeedsYourKey : SettingsText.ReplaceKeyRest;

    /// <summary>The key box's inline error (empty, too long); null otherwise.</summary>
    [ObservableProperty]
    public partial string? KeyError { get; set; }

    /// <summary>A short note after a save (an unexpected key shape); null otherwise.</summary>
    [ObservableProperty]
    public partial string? KeyNote { get; set; }

    /// <summary>The inline result under the row (gap2/SettingsStates A and B); null when nothing is wrong.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial SettingsProblem? Problem { get; set; }

    public bool HasProblem => Problem is not null;

    [ObservableProperty]
    public partial bool ShowProblemDetails { get; set; }

    /// <summary>Raised when the status changes after a save or a test (the view cross-fades "No key" to "Key saved").</summary>
    public event Action<RowStatus>? StatusSettled;

    internal void Settle(RowStatus status)
    {
        Status = status;
        StatusSettled?.Invoke(status);
    }

    private bool CanTest() => Status != RowStatus.Testing && Status != RowStatus.NeedsKey;

    [RelayCommand(CanExecute = nameof(CanTest))]
    private Task Test() => _owner.TestAsync(this);

    [RelayCommand]
    private void ReplaceKey()
    {
        if (!TakesKey)
            return;
        KeyError = null;
        IsKeyEntryOpen = true;
    }

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;

    [RelayCommand]
    private void ToggleProblemDetails() => ShowProblemDetails = !ShowProblemDetails;

    /// <summary>The problem's one button.</summary>
    [RelayCommand]
    private Task ProblemActionRun() => Problem?.Action switch
    {
        ProblemAction.ReplaceKey => Run(ReplaceKey),
        ProblemAction.TestAgain or ProblemAction.EditAddress => _owner.TestAsync(this),
        _ => Task.CompletedTask, // TryAgain: the key is still in the box; the person presses Save key again
    };

    private static Task Run(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    /// <summary>Stores the key typed in the row's box, then tests it. The caller clears its box when this returns true.</summary>
    public bool SaveKey(string key) => _owner.SaveKey(this, key);

    /// <summary>The test started by the last save (tests await it); a completed task when none runs.</summary>
    public Task Pending { get; internal set; } = Task.CompletedTask;

    private static string? DefaultHost(ConnectionConfig c) => c.Protocol switch
    {
        Core.Models.ProtocolFamily.AnthropicMessages => "api.anthropic.com",
        Core.Models.ProtocolFamily.Gemini => "generativelanguage.googleapis.com",
        _ => null,
    };
}
