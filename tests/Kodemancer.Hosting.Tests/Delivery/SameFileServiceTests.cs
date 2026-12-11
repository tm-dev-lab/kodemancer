using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Hosting.Tests.Delivery;

/// <summary>
/// M3-39: the app's same-file answer and Restore through Hosting, on the invoicer project with the question asked (real commits,
/// the person's version in the working folder). No run, no model, nothing pushed; the sandbox's context reads no user settings.
/// </summary>
public class SameFileServiceTests
{
    private static readonly string[] Layers = ["invoicer", "invoicer-review", "invoicer-final", "invoicer-final-met"];

    private static FixtureRepo Finished() => FixtureRepo.Build([.. Layers.Select(l => FixtureRepo.SourcePath("tests/fixtures/app/" + l))]);

    private static Dictionary<string, SameFileChoice> All(SameFileChoice choice) => new(StringComparer.Ordinal) { ["README.md"] = choice };

    [Fact]
    public void Answer_AskedQuestion_SavesTheChoice_TouchesNoFile_M3_39()
    {
        using var box = new HostingSandbox();
        using var repo = Finished();
        var q = SameFileScene.Ask(repo.Root, "012");
        var before = File.ReadAllBytes(repo.PathOf("README.md"));

        var answered = SameFileService.Answer(box.Context(), repo.Root, "012", All(SameFileChoice.Join), q.Id);

        Assert.True(answered.IsSuccess, answered.IsSuccess ? null : answered.Error.Message);
        Assert.Equal(SameFileStage.Answered, answered.Value.Stage);
        var saved = new StateStore(new DeliveryPaths(repo.Root)).Load("012").Value.State!.SameFile!;
        Assert.Equal(SameFileChoice.Join, Assert.Single(saved.Files).Choice);
        Assert.Equal(before, File.ReadAllBytes(repo.PathOf("README.md"))); // applied by the run, never here
    }

    [Fact]
    public void Answer_QuestionChangedSinceShown_IsRefused_NothingSaved_M3_39()
    {
        using var box = new HostingSandbox();
        using var repo = Finished();
        SameFileScene.Ask(repo.Root, "012");

        var answered = SameFileService.Answer(box.Context(), repo.Root, "012", All(SameFileChoice.KeepMine), "0000000000000000");

        Assert.Equal(SameFileCodes.Changed, answered.Error.Code);
        Assert.Equal(SameFileStage.Asked, new StateStore(new DeliveryPaths(repo.Root)).Load("012").Value.State!.SameFile!.Stage);
    }

    [Fact]
    public void Restore_DeliveredWithTheAisVersion_PutsYourExactBytesBack_M3_39()
    {
        using var box = new HostingSandbox();
        using var repo = Finished();
        SameFileScene.Ask(repo.Root, "012", moment: SameFileScene.Moment.Delivered, choice: SameFileChoice.KeepAi);
        var backups = new FileBackups(new DeliveryPaths(repo.Root), "012");
        var yours = Assert.Single(backups.List().Value, b => b.Shown);

        var restored = SameFileService.Restore(box.Context(), repo.Root, "012", yours.Id);

        Assert.True(restored.IsSuccess, restored.IsSuccess ? null : restored.Error.Message);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(SameFileScene.Yours), File.ReadAllBytes(repo.PathOf("README.md")));
        Assert.Contains(backups.List().Value, b => b.Kind == BackupKind.BeforeRestore); // the AI's version is kept too
    }

    [Fact]
    public void Restore_UnknownBackup_IsAnError_M3_39()
    {
        using var box = new HostingSandbox();
        using var repo = Finished();
        SameFileScene.Ask(repo.Root, "012");

        Assert.Equal(BackupCodes.NotFound, SameFileService.Restore(box.Context(), repo.Root, "012", "nope").Error.Code);
    }
    /// <summary>
    /// M3-39 with M3-36: Join both is made only by a run, and every run (after an answer, after a kill) goes through Prepare,
    /// which refuses while a spending limit was lost with a damaged settings file; Check again joins nothing (no model).
    /// </summary>
    [Fact]
    public void Prepare_JoinAnsweredWithLimitsLost_IsRefused_NothingJoinedOrSpent_M3_39()
    {
        using var box = new HostingSandbox();
        using var repo = Finished();
        var q = SameFileScene.Ask(repo.Root, "012");
        Assert.True(SameFileService.Answer(box.Context(), repo.Root, "012", All(SameFileChoice.Join), q.Id).IsSuccess);
        var settings = ProjectSettingsStore.FileFor(box.Context(), repo.Root)!;
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        File.WriteAllText(settings, "{\"feature_limit_usd\": -4}"); // a limit that cannot be read back
        Assert.Single(SettingsRepair.Repair(box.Context(), null, repo.Root, DateTimeOffset.UnixEpoch)); // project open: reset, marked lost
        var readme = File.ReadAllBytes(repo.PathOf("README.md"));
        var spendFile = new DeliveryPaths(repo.Root).SpendFile("012");
        var spent = File.Exists(spendFile) ? File.ReadAllBytes(spendFile) : null;

        var prepared = DeliveryService.Prepare(box.Context(), repo.Root, new DeliverySettings("012"), box.WriteConfig(HostingSandbox.AnthropicConfig),
            NoCatalog);

        Assert.Equal(ProjectSettingsStore.LimitsLostCode, prepared.Error.Code);
        var saved = new StateStore(new DeliveryPaths(repo.Root)).Load("012").Value.State!.SameFile!;
        Assert.Equal(SameFileStage.Answered, saved.Stage); // the answer is kept for the run after the limits are set again
        Assert.All(saved.Files, f => Assert.Null(f.Joined));
        Assert.Equal(spent, File.Exists(spendFile) ? File.ReadAllBytes(spendFile) : null);
        Assert.Equal(readme, File.ReadAllBytes(repo.PathOf("README.md")));
    }

    private static Core.Catalog.ModelCatalog NoCatalog() => throw new InvalidOperationException("the catalog is loaded only after the settings");
}
