using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using DiffLineList = System.Collections.Generic.IReadOnlyList<Kodemancer.Presentation.Finish.DiffLine>;
using SameFileStepList = System.Collections.Generic.IReadOnlyList<Kodemancer.Presentation.Finish.SameFileStep>;

namespace Kodemancer.App.Views;

/// <summary>M3-39 (gap3/SameFile 1-7): the x:Bind functions of the same-file question. Visibility and lists only; no rule lives here.</summary>
public static partial class Ui
{
    /// <summary>The question's card beside the feature's card (asked, or its answer being applied).</summary>
    public static Visibility SameFileShown(DeliveryPage? page) => Show(page is { IsSameFile: true });

    public static Visibility SameFileAsked(DeliveryPage? page) => Show(page is { SameFileAsked: true });

    public static Visibility SameFileApplying(DeliveryPage? page) => Show(page is { SameFileApplying: true });

    /// <summary>"Waiting for you" on the feature's card (amber).</summary>
    public static Visibility SameFileWaitBadge(DeliveryPage? page) => Show(page is { SameFileAsked: true });

    /// <summary>"Delivering" on the feature's card (brand colour).</summary>
    public static Visibility SameFileDeliveringBadge(DeliveryPage? page) => Show(page is { SameFileApplying: true });

    /// <summary>The one choice for every file (frames 1 and 3): hidden while the per-file choices are open (frame 4).</summary>
    public static Visibility SameFileAllChoices(DeliveryPage? page, bool perFile) => Show(page is { SameFileAsked: true } && !perFile);

    public static Visibility SameFileCanJoin(DeliveryPage? page, bool perFile) => Show(page is { SameFileAsked: true, SameFile.CanJoinAll: true } && !perFile);

    /// <summary>A file that cannot be joined: the hint says to keep one version, without the Recommended badge.</summary>
    public static Visibility SameFileCannotJoin(DeliveryPage? page, bool perFile) => Show(page is { SameFileAsked: true, SameFile.CanJoinAll: false } && !perFile);

    public static Visibility SameFileCanSeeDifferences(DeliveryPage? page) => Show(page is { SameFileAsked: true, SameFile.CanSeeDifferences: true });

    public static Visibility SameFileDifferences(DeliveryPage? page, bool open) => Show(open && page is { SameFileAsked: true, SameFile.CanSeeDifferences: true });

    /// <summary>"Show details · choose for each file": only with several files.</summary>
    public static Visibility SameFileMany(DeliveryPage? page) => Show(page is { SameFileAsked: true, SameFile.Many: true });

    public static Visibility SameFilePerFile(DeliveryPage? page, bool open) => Show(open && page is { SameFileAsked: true, SameFile.Many: true });

    // Frame 2: the one file's differences.
    public static DiffLineList OnlyMineLines(DeliveryPage? page) => page?.SameFile?.Only?.MineLines ?? [];

    public static DiffLineList OnlyAiLines(DeliveryPage? page) => page?.SameFile?.Only?.AiLines ?? [];

    public static string OnlyDiffHeading(DeliveryPage? page) => page?.SameFile?.Only?.DiffHeading ?? string.Empty;

    public static string OnlyJoinKeeps(DeliveryPage? page) => page?.SameFile?.Only?.JoinKeeps ?? string.Empty;

    public static SameFileStepList SameFileSteps(DeliveryPage? page) => page?.SameFile?.Steps ?? [];

    public static Visibility DeliveryCanGoOn(DeliveryPage? page) => Show(page is { CanGoOn: true });

    /// <summary>Frame 6: the versions not kept, each with Restore.</summary>
    public static Visibility DeliveryRestores(DeliveryPage? page) => Show(page is { HasRestores: true });

    /// <summary>"Open the report" on the feature's card: not while held (its panel has it) nor while the same-file question is open (frame 1).</summary>
    public static Visibility DeliveryCanReport(DeliveryPage? page) => Show(page is { IsHeld: false, IsSameFile: false });

    /// <summary>What Restore did, on the delivered card (the question's own card says the rest).</summary>
    public static Visibility RestoreOutcome(DeliveryPage? page, string text) => Show(page is { Stage: DeliveryStage.Delivered } && text.Length > 0);

    /// <summary>The Needs-you panel's line beside the buttons, except on the same-file panel (its own Recommended line).</summary>
    public static Visibility WaitAside(string aside, WaitKind kind) => Show(aside.Length > 0 && kind != WaitKind.SameFile);
}
