using Kodemancer.Presentation.Review;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-12: the Review page behind the shell's navigation. It follows the open project (the task waiting for the person's
/// acceptance, else the last delivered one) and a Board card opens its own task there (the card travels to the header).
/// </summary>
public sealed partial class ShellViewModel
{
    private ReviewViewModel? _review;

    /// <summary>The Review page's view model (created on first use).</summary>
    public ReviewViewModel Review => _review ??= CreateReview();

    /// <summary>The Board card the person opened last (the connected animation's source); null when Review was opened otherwise.</summary>
    public string? OpenedCard { get; private set; }

    private ReviewViewModel CreateReview()
    {
        // The catalog (for each model's lab) loads on first use, which the page makes off the UI thread.
        var labs = new Lazy<LabOf>(() => ReviewReader.Labs(Session.ProjectSessionOptions.DefaultCatalog()));
        var review = new ReviewViewModel(new ReviewDeps(_services.Dispatcher, _services.Clipboard, _services.FileOpener, _services.ReviewAnswer,
            _services.Time, model => labs.Value(model), () => Navigate(ShellPage.Board)));
        review.AnswerSaved += () => StartWithIdentity(_runs.Kick); // M3-38 // accepted or sent back: the feature goes on, as after a raised limit (M3-28)
        review.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ReviewViewModel.SceneWord) && Page == ShellPage.Review)
                OnPropertyChanged(nameof(SceneState));
        };
        return review;
    }

    /// <summary>A lane card was opened: Review shows its task.</summary>
    private void OpenReview(ReviewTarget target)
    {
        if (Project is not { } project)
            return;
        OpenedCard = target.TaskId;
        _ = Review.OpenAsync(project.Root, target);
        Navigate(ShellPage.Review);
        OpenedCard = null;
    }
}
