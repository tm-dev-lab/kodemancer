using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Core.Delivery.Planner;

namespace Kodemancer.Presentation.Shell;

/// <summary>One option of a planner question (Main): its text, "Recommended", and whether it is chosen.</summary>
public sealed partial class OptionViewModel(QuestionViewModel owner, PlanOption option, bool recommended) : ObservableObject
{
    public string Id { get; } = option.Id;

    public string Text { get; } = option.Text;

    public bool IsRecommended { get; } = recommended;

    /// <summary>The radio group: one per question.</summary>
    public string Group => owner.Group;

    /// <summary>The option can still be chosen (the question waits for its answer).</summary>
    public bool IsOpen => !owner.Answered;

    /// <summary>What Narrator reads: "The same 12 fields as the JSON export, Recommended".</summary>
    public string Name => IsRecommended ? Text + ", " + ConversationText.Recommended : Text;

    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    partial void OnIsChosenChanged(bool value)
    {
        if (value)
            owner.Choose(this);
    }
}

/// <summary>
/// One planner question (RPL-033: 2 to 4 options, the recommended one and why). While it waits, the human picks an option
/// and may add a note; once answered it stays visible with the chosen option and the note (Main). Kept by question id across
/// reloads, so a reload never drops a choice being made. M3-22d (owner, 2026-12-11): a last choice, "Other: write your own
/// answer", opens a text box under it whose text is the answer (no option is forced, and the note is hidden for that question).
/// </summary>
public sealed partial class QuestionViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly bool _ready;

    public QuestionViewModel(string specId, PlanQuestion question, int number, int total, PlanAnswer? answer, Action changed)
    {
        ArgumentNullException.ThrowIfNull(question);
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Id = question.Id;
        Group = "q-" + specId + "-" + question.Id;
        Answered = answer is not null;
        Heading = ConversationText.QuestionOf(number, total, Answered);
        Text = question.Text;
        Why = ConversationText.WhyRecommended(question.Why);
        Options = question.Options.Select(o => new OptionViewModel(this, o, o.Id == question.Recommended)).ToList();
        if (answer is { IsOwn: true })
        {
            OwnChosen = true;
            Own = answer.Own!;
        }
        else if (answer is not null)
        {
            Note = answer.Note ?? string.Empty;
            foreach (var o in Options)
                o.IsChosen = o.Id == answer.OptionId;
        }
        _ready = true; // choices set while building are not changes
    }

    public string Id { get; }

    public string Group { get; }

    public bool Answered { get; }

    public string Heading { get; }

    public string Text { get; }

    public string Why { get; }

    public IReadOnlyList<OptionViewModel> Options { get; }

    /// <summary>The optional note for the AI; shown as "Your note:" once answered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    public partial string Note { get; set; } = string.Empty;

    public bool HasNote => Answered && Note.Trim().Length > 0;

    public OptionViewModel? Chosen => Options.FirstOrDefault(o => o.IsChosen);

    /// <summary>M3-22d: "Other: write your own answer" is picked; its text box shows under it and the note is hidden.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNote), nameof(ShowOwnBox), nameof(HasOwnAnswer))]
    public partial bool OwnChosen { get; set; }

    /// <summary>M3-22d: the person's own answer, sent as the answer when <see cref="OwnChosen"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwnAnswer))]
    public partial string Own { get; set; } = string.Empty;

    /// <summary>The optional note box: while the question waits, unless the person writes their own answer.</summary>
    public bool ShowNote => !Answered && !OwnChosen;

    /// <summary>The own-answer box: picked and still waiting.</summary>
    public bool ShowOwnBox => !Answered && OwnChosen;

    /// <summary>Answered in the person's own words ("Your answer: …" under the card).</summary>
    public bool HasOwnAnswer => Answered && OwnChosen && Own.Trim().Length > 0;

    /// <summary>The "Other" choice can still be picked (the question waits for its answer).</summary>
    public bool IsOpen => !Answered;

    public string OtherText { get; } = ConversationText.OtherOption;

    partial void OnOwnChosenChanged(bool value)
    {
        if (value)
        {
            foreach (var o in Options)
                o.IsChosen = false;
        }
        if (_ready)
            _changed();
    }

    partial void OnOwnChanged(string oldValue, string newValue)
    {
        // Only a change of completeness matters to Send (empty text disables it); not every keystroke.
        if (_ready && OwnChosen && (oldValue.Trim().Length > 0) != (newValue.Trim().Length > 0))
            _changed();
    }

    internal void Choose(OptionViewModel chosen)
    {
        foreach (var o in Options.Where(o => !ReferenceEquals(o, chosen)))
            o.IsChosen = false;
        if (OwnChosen)
            OwnChosen = false; // raises the change itself
        else if (_ready)
            _changed();
    }

    /// <summary>
    /// The answer to send: the chosen option and the note (null when empty), or (M3-22d) the person's own words with no option;
    /// null while nothing is chosen or the own answer is still empty.
    /// </summary>
    public PlanAnswer? Answer => OwnChosen
        ? Own.Trim().Length > 0 ? PlanAnswer.Written(Id, Own) : null
        : Chosen is { } c ? new PlanAnswer(Id, c.Id, Note.Trim().Length == 0 ? null : Note.Trim()) : null;

    /// <summary>Whether this question shows the same question as <paramref name="question"/> in the same answered state.</summary>
    public bool Matches(PlanQuestion question, PlanAnswer? answer) =>
        question.Id == Id && question.Text == Text && Answered == (answer is not null)
        && Options.Select(o => o.Id).SequenceEqual(question.Options.Select(o => o.Id));
}
