using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-39 (gap3/SameFile 7): "you and the AI changed the same file" in Needs you. The same sentence and choices as the feature's
/// Delivery page; each choice opens that page and answers there (one place saves answers), and "See the differences" opens it on
/// them. When the feature runs on its own, the question says Autonomous never chooses this.
/// </summary>
public sealed partial class DecisionPanelViewModel
{
    public const string SameFileJoinOption = "same_file_join";

    public const string SameFileKeepMineOption = "same_file_keep_mine";

    public const string SameFileKeepAiOption = "same_file_keep_ai";

    public const string SameFileDifferencesOption = "same_file_differences";

    public bool IsSameFile => Kind == WaitKind.SameFile;

    /// <summary>Join both is offered (every file can be joined): the Recommended line shows with it.</summary>
    public bool SameFileCanJoin => IsSameFile && Primary?.Option == SameFileJoinOption;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task SeeDifferences() => Choose(new WaitChoice(SameFileDifferencesOption, SameFileText.SeeDifferences, false));

    private static (string Title, string Body, WaitChoice? Join, WaitChoice Mine, WaitChoice Ai) SameFileChoices(WaitFacts? facts)
    {
        var files = facts?.SameFiles ?? [];
        var body = (files.Count == 1 ? SameFileText.WhichOne : SameFileText.WhichMany) + (facts?.Autonomous == true ? " " + SameFileText.AutonomousNever : string.Empty);
        return (files.Count == 0 ? SameFileText.NeedsYouTitle : SameFileText.Question(files), body,
            facts?.SameFileCanJoin == true ? new WaitChoice(SameFileJoinOption, SameFileText.JoinBoth, false) : null,
            new WaitChoice(SameFileKeepMineOption, SameFileText.KeepMine, false),
            new WaitChoice(SameFileKeepAiOption, SameFileText.KeepAi, false));
    }
}
