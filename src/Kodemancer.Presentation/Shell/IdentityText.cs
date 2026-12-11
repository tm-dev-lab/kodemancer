namespace Kodemancer.Presentation.Shell;

/// <summary>M3-38: the words of the name and email form and its outcomes, as the approved gap3/GitName frames draw them.</summary>
public static class IdentityText
{
    public const string Title = "Add your name and email";
    public const string Body = "Kodemancer signs the work it saves on this computer with your name and email, so you can always see who made each change. You add them once; every project on this computer uses them.";
    public const string NameLabel = "Your name";
    public const string EmailLabel = "Your email";

    /// <summary>G1's info line while the finished work waits (delivery).</summary>
    public const string CancelNoteDelivery = "If you cancel, the finished work waits safely until you add them.";

    /// <summary>The same line where a repository is being created (no frame; the same shape).</summary>
    public const string CancelNoteRepository = "If you cancel, nothing is created until you add them.";

    /// <summary>The same line before the work starts (approve, Continue).</summary>
    public const string CancelNoteStart = "If you cancel, nothing starts. Your plan stays approved until you add them.";

    /// <summary>The Board's line after that Cancel.</summary>
    public const string NothingStarted = "Nothing started. Add your name and email to start the work: Continue asks for them.";
    public const string NothingStartedResume = "Nothing started. Add your name and email to go on with the work: Resume asks for them.";

    /// <summary>The same line in the Autonomous dialog (no frame; the same shape).</summary>
    public const string CancelNoteAutonomy = "Your answer is saved with your name, so add them before you turn on Autonomous.";

    public const string Footer = "Saved on this computer only.";
    public const string Cancel = "Cancel";
    public const string Save = "Save";
    public const string Saving = "Saving…";

    public const string NameEmpty = "Add your name.";
    public const string NameInvalid = "A name cannot have < or > or a line break.";
    public const string EmailEmpty = "Add your email.";

    /// <summary>The generic example when nothing typed can serve as one.</summary>
    public const string ExampleEmail = "name@example.com";

    /// <summary>G2: "An email needs an @, like ana@invoicer.app."</summary>
    public static string EmailNoAt(string example) => $"An email needs an @, like {example}.";

    public static string EmailInvalid(string example) => $"This email is not complete. It should look like {example}.";

    public const string SaveFailed = "Your name and email could not be saved. Nothing was changed. Try again.";
    /// <summary>The email failed and the name written before it could not be put back (review M3-38 F-02).</summary>
    public const string PartlySaved = "Your email could not be saved, and your name may have changed. Try again.";
    public const string NameTooLong = "This name is too long. Use 256 characters or fewer.";
    public const string EmailTooLong = "This email is too long. Use 256 characters or fewer.";
    public const string GitMissing = "Your name and email could not be saved, because Git could not be started on this computer.";

    /// <summary>G3's bar: bold "Saved." then the rest.</summary>
    public const string SavedLead = "Saved.";

    public static string SavedRest(string name) => $" Your work on this computer is signed as {name}.";

    public const string CloseBar = "Close";

    /// <summary>G1's Needs-you line ("Your name and email · this computer").</summary>
    public const string NeedsYouTitle = "Your name and email";

    public const string NeedsYouNav = "Your name and email · this computer";

    public const string NeedsYouBody = "The finished work waits safely until you add your name and email. Kodemancer signs the work it saves on this computer with them.";
}
