using CommunityToolkit.Mvvm.ComponentModel;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Review;

/// <summary>
/// M3-12: "What changed" on the Review page: the diff is read off the UI thread apart from the facts (StatesA: a diff Git
/// cannot read leaves the proof on screen), then the file buttons and the selected file's rows.
/// </summary>
public sealed partial class ReviewViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SceneWord))]
    public partial DiffState DiffState { get; private set; } = DiffState.Loading;

    [ObservableProperty]
    public partial PresentationError? DiffProblem { get; private set; }

    /// <summary>"3 files · +84 −21" once the diff is read.</summary>
    [ObservableProperty]
    public partial string Counts { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenInEditorCommand))]
    public partial IReadOnlyList<FileChip> Files { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<DiffRow> UnifiedRows { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SideRow> SideRows { get; private set; } = [];

    /// <summary>A sentence in place of the selected file's lines (not text, too large, no lines), or under the list (no changes, more files).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFileNote))]
    public partial string FileNote { get; private set; } = string.Empty;

    /// <summary>The note replaces the rows.</summary>
    public bool HasFileNote => FileNote.Length > 0;

    [ObservableProperty]
    public partial string MoreFiles { get; private set; } = string.Empty;

    /// <summary>The selected file's index in <see cref="Files"/> (0 when none).</summary>
    public int SelectedFile { get; private set; }

    private async Task LoadDiffAsync(string root, ReviewFacts facts, int generation)
    {
        var diff = await Task.Run(() => ReviewReader.ReadDiff(root, facts)).ConfigureAwait(false);
        await OnUi(() =>
        {
            if (generation != _generation && _facts?.DiffHead != facts.DiffHead)
                return;
            ApplyDiff(diff);
        }).ConfigureAwait(false);
    }

    private DiffSet _diff = DiffSet.Empty;

    private void ApplyDiff(Result<DiffSet, PresentationError> diff)
    {
        if (!diff.TryGetValue(out var set))
        {
            (DiffProblem, DiffState, Counts, Files) = (diff.Error, DiffState.Failed, string.Empty, []);
            (UnifiedRows, SideRows, FileNote, MoreFiles) = ([], [], string.Empty, string.Empty);
            return;
        }
        _diff = set;
        DiffProblem = null;
        Counts = ReviewText.Counts(set.Files.Count + set.HiddenFiles, set.Added, set.Deleted);
        MoreFiles = set.HiddenFiles > 0 ? ReviewText.MoreFiles(set.HiddenFiles, set.Files.Count) : string.Empty;
        Select(Math.Clamp(SelectedFile, 0, Math.Max(0, set.Files.Count - 1)));
        DiffState = DiffState.Ready;
    }

    /// <summary>Shows one file's rows (the file buttons).</summary>
    public void Select(int index)
    {
        SelectedFile = index;
        var granted = _facts?.Granted ?? [];
        Files = _diff.Files.Select((f, i) =>
        {
            var allowed = granted.Contains(f.Path, StringComparer.OrdinalIgnoreCase); // M3-34
            return new FileChip(i, f.Path, ReviewText.Added(f.Added), ReviewText.Deleted(f.Deleted),
                ReviewText.FileName(f.Path, f.Added, f.Deleted, allowed), i == index) { Allowed = allowed ? ReviewText.AllowedByYou : string.Empty };
        }).ToList();
        var file = index < _diff.Files.Count ? _diff.Files[index] : null;
        UnifiedRows = file?.Unified ?? [];
        SideRows = file?.SideBySide ?? [];
        FileNote = file is null ? ReviewText.NoFileChanges : file.Shape switch
        {
            DiffFileShape.Binary => ReviewText.NotText,
            DiffFileShape.TooLarge => ReviewText.TooLarge(file.Added + file.Deleted),
            DiffFileShape.NoLines => ReviewText.OnlySettingsChanged,
            _ => string.Empty,
        };
    }
}
