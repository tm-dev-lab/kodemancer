using Kodemancer.Core.Delivery.Intake;

namespace Kodemancer.Presentation.Intake;

/// <summary>What the Board's intake panel shows (gap2/Intake and IntakeEdges); <see cref="Hidden"/> leaves the Board as it was.</summary>
public enum IntakeMode
{
    Hidden,

    /// <summary>The offer is being read (Git, the file list, the notes, the model's price): no model call.</summary>
    Reading,

    /// <summary>"Let Kodemancer get to know … first" (with the no-service inset when no AI service is ready).</summary>
    Offer,

    /// <summary>A large repository or monorepo: one part at a time, each with a rough cost (IntakeEdges B).</summary>
    Large,

    /// <summary>Git is in the middle of something: explained, Check again (IntakeEdges C).</summary>
    Git,

    /// <summary>The analysis runs: five plain steps, the time and the money against the limit, Stop.</summary>
    Running,

    /// <summary>The analysis ended without a summary (stopped, limit, failed): what happened and Analyze again.</summary>
    Ended,

    /// <summary>A summary is written and not checked yet: "Open the summary".</summary>
    Review,

    /// <summary>A project set up on another computer: its state was rebuilt from Git (IntakeEdges A).</summary>
    Rebuilt,
}

/// <summary>One of the five steps of the progress inset.</summary>
public enum StepState
{
    Todo,
    Now,
    Done,
}

/// <summary>A step row: its words and whether it is done, under way or still to come.</summary>
public sealed record IntakeStepRow(IntakeStep Step, string Text, StepState State)
{
    public bool IsDone => State == StepState.Done;

    public bool IsNow => State == StepState.Now;

    public bool IsTodo => State == StepState.Todo;
}

/// <summary>A part of a large repository (or Everything): its name, size and rough cost; <see cref="Over"/> is over the limit.</summary>
public sealed record IntakePartRow(string? Folder, string Name, string Size, string Cost, bool Over)
{
    public bool IsEverything => Folder is null;

    /// <summary>The row's radio button is the chosen one.</summary>
    public bool Chosen { get; init; }

    /// <summary>Narrator's name for the row: "web, 3,310 files, about $1.20".</summary>
    public string Spoken => Name + ", " + Size + ", " + Cost;
}

/// <summary>A file of notes for other AI tools, as the details list it: its path and its size in words.</summary>
public sealed record IntakeNoteRow(string Path, string Files);

/// <summary>The checklist's rows on the Board's right (gap2/Intake): done, current or still to come.</summary>
public sealed record ChecklistRow(int Number, string Title, string Sub, StepState State)
{
    public bool IsDone => State == StepState.Done;

    public bool IsNow => State == StepState.Now;

    public string NumberText => Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>What the panel's buttons open in the shell.</summary>
/// <param name="NewFeature">"Skip, plan a feature": the Board's New feature flyout.</param>
/// <param name="Settings">"Connect an AI service": Settings.</param>
/// <param name="Summary">A summary was written, or "Open the summary": the result page (IntakeResult).</param>
public sealed record IntakeActions(Action NewFeature, Action Settings, Action<string> Summary);
