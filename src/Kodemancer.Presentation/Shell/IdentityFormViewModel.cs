using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Processes;

namespace Kodemancer.Presentation.Shell;

/// <summary>Writes the name and email (Hosting's <see cref="GitIdentityWriter.SaveAsync"/>; tests: a fake). Returns the saved name.</summary>
public delegate Task<Result<string, PresentationError>> IdentitySave(string name, string email, CancellationToken ct);

/// <summary>
/// M3-38 (gap3/GitName): the name and email form. Save checks the two fields (G2's one-line email error) and only then writes
/// them, through <see cref="IdentitySave"/>; Cancel writes nothing. After a Save the owner's blocked step goes on by itself
/// (<see cref="Saved"/>). A failed write is said in plain words, its code apart. Results, never exceptions.
/// </summary>
public sealed partial class IdentityFormViewModel(IdentitySave save) : ObservableObject
{
    private readonly IdentitySave _save = save ?? throw new ArgumentNullException(nameof(save));
    private bool _checked;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameError))]
    public partial string NameError { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEmailError))]
    public partial string EmailError { get; private set; } = string.Empty;

    /// <summary>The write failed: plain words (the code is <see cref="ProblemCode"/>, behind details).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string Problem { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ProblemCode { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(CancelCommand))]
    public partial bool IsSaving { get; private set; }

    /// <summary>The info line under the fields (where the form is: delivery, a new repository, the Autonomous answer).</summary>
    [ObservableProperty]
    public partial string CancelNote { get; set; } = IdentityText.CancelNoteDelivery;

    /// <summary>The form's own Cancel: off where its host already has one (the Autonomous dialog).</summary>
    public bool ShowsCancel { get; init; } = true;

    /// <summary>What changed for a screen reader, once: the new error or problem; empty otherwise.</summary>
    [ObservableProperty]
    public partial string Announcement { get; private set; } = string.Empty;

    public bool HasNameError => NameError.Length > 0;

    public bool HasEmailError => EmailError.Length > 0;

    public bool HasProblem => Problem.Length > 0;

    public string SaveText => IsSaving ? IdentityText.Saving : IdentityText.Save;

    /// <summary>The name and email were written; the argument is the saved name.</summary>
    public event Action<string>? Saved;

    /// <summary>Cancel: nothing was written.</summary>
    public event Action? Canceled;

    /// <summary>A fresh form (opened again): empty fields, no errors.</summary>
    public void Reset()
    {
        (Name, Email, NameError, EmailError, Problem, ProblemCode, Announcement) =
            (string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        _checked = false;
    }

    // After the first Save, the errors follow the typing, so a fixed field clears its line at once.
    partial void OnNameChanged(string value)
    {
        if (_checked)
            Validate(announce: false);
    }

    partial void OnEmailChanged(string value)
    {
        if (_checked)
            Validate(announce: false);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task Save()
    {
        _checked = true;
        if (!Validate(announce: true))
            return;
        IsSaving = true;
        (Problem, ProblemCode) = (string.Empty, string.Empty);
        Result<string, PresentationError> saved;
        try
        {
            saved = await _save(Name, Email, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            saved = new PresentationError(GitIdentityWriter.SaveFailedCode, ex.GetType().Name + ": " + ex.Message);
        }
        IsSaving = false;
        if (saved.TryGetValue(out var name))
        {
            Saved?.Invoke(name);
            return;
        }
        Problem = saved.Error.Code switch
        {
            GitIdentityWriter.GitNotFoundCode => IdentityText.GitMissing,
            GitIdentityWriter.PartlySavedCode => IdentityText.PartlySaved,
            _ => IdentityText.SaveFailed,
        };
        ProblemCode = saved.Error.Code;
        Announcement = Problem;
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Cancel() => Canceled?.Invoke();

    private bool CanAct() => !IsSaving;

    private bool Validate(bool announce)
    {
        var problem = GitIdentityWriter.Check(Name, Email);
        NameError = problem switch
        {
            IdentityProblem.NameEmpty => IdentityText.NameEmpty,
            IdentityProblem.NameInvalid => IdentityText.NameInvalid,
            IdentityProblem.NameTooLong => IdentityText.NameTooLong,
            _ => string.Empty,
        };
        // The email has its own line even when the name is the first problem.
        EmailError = GitIdentityWriter.CheckEmail(Email) switch
        {
            IdentityProblem.EmailEmpty => IdentityText.EmailEmpty,
            IdentityProblem.EmailNoAt => IdentityText.EmailNoAt(Example(Email)),
            IdentityProblem.EmailInvalid => IdentityText.EmailInvalid(Example(Email)),
            IdentityProblem.EmailTooLong => IdentityText.EmailTooLong,
            _ => string.Empty,
        };
        var first = NameError.Length > 0 ? NameError : EmailError;
        if (announce && first.Length > 0)
            Announcement = first;
        return problem == IdentityProblem.None;
    }

    /// <summary>
    /// The example in the email's error: what was typed with its first dot as the @ when that makes a valid email
    /// ("ana.invoicer.app" gives "ana@invoicer.app", as G2 draws it), else <see cref="IdentityText.ExampleEmail"/>.
    /// </summary>
    public static string Example(string? typed)
    {
        var t = typed?.Trim() ?? string.Empty;
        var dot = t.IndexOf('.', StringComparison.Ordinal);
        if (t.Contains('@', StringComparison.Ordinal) || dot <= 0)
            return IdentityText.ExampleEmail;
        var guess = t[..dot] + "@" + t[(dot + 1)..];
        return GitIdentityWriter.CheckEmail(guess) == IdentityProblem.None ? guess : IdentityText.ExampleEmail;
    }

    /// <summary>The app's write: Hosting through the process runner, in <paramref name="folder"/>.</summary>
    public static IdentitySave Hosted(IProcessRunner runner, Func<string> folder) => async (name, email, ct) =>
    {
        var saved = await GitIdentityWriter.SaveAsync(runner, name, email, folder(), ct).ConfigureAwait(false);
        return saved.IsSuccess ? saved.Value : new PresentationError(saved.Error.Code, saved.Error.Message);
    };
}
