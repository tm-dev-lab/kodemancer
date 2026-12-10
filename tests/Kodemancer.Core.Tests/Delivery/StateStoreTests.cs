using System.Text;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

public sealed class StateStoreTests : IDisposable
{
    private readonly string _repo = Directory.CreateTempSubdirectory("km-delivery-").FullName;

    public void Dispose() => Directory.Delete(_repo, recursive: true);

    private DeliveryPaths Paths => new(_repo);

    private static SpecState SampleState() => new()
    {
        SpecId = "M2",
        Status = SpecStatus.InProgress,
        Approval = new SpecApproval(DateTimeOffset.Parse("2026-12-10T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture), "owner", new string('a', 64)),
        Tasks =
        [
            new TaskState
            {
                TaskId = "T01",
                Status = DeliveryTaskStatus.ChangesRequested,
                Attempts = 1,
                AttemptLog = [new AttemptRecord(1, TaskTier.Normal, "model-x", DateTimeOffset.UnixEpoch), new AttemptRecord(2, TaskTier.Complex, null, DateTimeOffset.UnixEpoch)],
                TestedSha = "abc",
                RejectedShas = ["abc"],
                Findings = [new Finding("F-01", FindingSeverity.High, "a.cs:3", "bug", "no bug", "fix it", FindingStatus.Open)],
                Block = new BlockInfo("tests_failed", BlockClass.Quality, "same failure twice"),
                NeedsYou = [new NeedsYouRecord(NeedsYouKind.HostSetup, "install a tool", DateTimeOffset.UnixEpoch)],
                ApprovalHash = AtomicFile.Hash("task"u8),
            },
            new TaskState { TaskId = "T02" },
        ],
    };

    [Fact]
    public void Write_ExpectedHashMatches_ReplacesAndReturnsNewHash_DLV005()
    {
        var path = Path.Combine(_repo, "f.txt");
        var first = AtomicFile.Write(path, "one"u8, expectedHash: null).Value;
        var second = AtomicFile.Write(path, "two"u8, first);
        Assert.True(second.IsSuccess);
        Assert.Equal(AtomicFile.Hash("two"u8), second.Value);
        Assert.Equal("two", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_repo, "*.tmp"));
    }

    [Fact]
    public void Write_FileChangedUnderneath_IsExternalEditAndKeepsFile_DLV005()
    {
        var path = Path.Combine(_repo, "f.txt");
        var hash = AtomicFile.Write(path, "one"u8, null).Value;
        File.WriteAllText(path, "edited by a human");
        var r = AtomicFile.Write(path, "two"u8, hash);
        Assert.Equal(DeliveryCodes.ExternalEdit, r.Error.Code);
        Assert.Equal("edited by a human", File.ReadAllText(path));
    }

    [Fact]
    public void Write_MustNotExistButExists_IsExternalEdit_DLV005()
    {
        var path = Path.Combine(_repo, "f.txt");
        File.WriteAllText(path, "already here");
        Assert.Equal(DeliveryCodes.ExternalEdit, AtomicFile.Write(path, "x"u8, null).Error.Code);
        Assert.Equal("already here", File.ReadAllText(path));
    }

    [Fact]
    public void Write_ExpectedButRemoved_IsExternalEdit_DLV005()
    {
        var path = Path.Combine(_repo, "f.txt");
        var hash = AtomicFile.Write(path, "one"u8, null).Value;
        File.Delete(path);
        Assert.Equal(DeliveryCodes.ExternalEdit, AtomicFile.Write(path, "two"u8, hash).Error.Code);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Write_ParentIsAFile_IsIoError_DLV006()
    {
        File.WriteAllText(Path.Combine(_repo, "blocker"), "x");
        Assert.Equal(DeliveryCodes.IoError, AtomicFile.Write(Path.Combine(_repo, "blocker", "f.txt"), "x"u8, null).Error.Code);
    }

    [Fact]
    public void Read_MissingFile_IsNotExisting()
    {
        var snap = AtomicFile.Read(Path.Combine(_repo, "none")).Value;
        Assert.False(snap.Exists);
        Assert.Null(snap.Hash);
    }

    [Fact]
    public void SaveLoad_FullState_RoundTrips_DLV008_DLV009()
    {
        var store = new StateStore(Paths);
        var saved = store.Save(SampleState(), expectedHash: null).Value;
        var loaded = store.Load("M2").Value;
        Assert.Equal(saved.Hash, loaded.Hash);
        var original = SampleState();
        var state = loaded.State!;
        Assert.Equal(original.Status, state.Status);
        Assert.Equal(original.Approval, state.Approval);
        var t1 = state.Tasks[0];
        Assert.Equal(DeliveryTaskStatus.ChangesRequested, t1.Status);
        Assert.Equal(original.Tasks[0].AttemptLog, t1.AttemptLog);
        Assert.Equal(original.Tasks[0].Findings, t1.Findings);
        Assert.Equal(original.Tasks[0].Block, t1.Block);
        Assert.Equal(original.Tasks[0].NeedsYou, t1.NeedsYou);
        Assert.Equal(["abc"], t1.RejectedShas);
        Assert.Equal(original.Tasks[0].ApprovalHash, t1.ApprovalHash);
        Assert.Equal(DeliveryTaskStatus.Todo, state.Tasks[1].Status);
    }

    [Fact]
    public void Save_EnumsAsStableStrings_NotOrdinals()
    {
        new StateStore(Paths).Save(SampleState(), null);
        var json = File.ReadAllText(Paths.StateFile("M2"));
        Assert.Contains("\"CHANGES_REQUESTED\"", json, StringComparison.Ordinal);
        Assert.Contains("\"spec_id\": \"M2\"", json, StringComparison.Ordinal);
        Assert.Contains("\"QUALITY\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_StaleHash_IsExternalEdit_DLV005()
    {
        var store = new StateStore(Paths);
        var first = store.Save(SampleState(), null).Value;
        store.Save(SampleState() with { Status = SpecStatus.Blocked }, first.Hash);
        Assert.Equal(DeliveryCodes.ExternalEdit, store.Save(SampleState(), first.Hash).Error.Code);
    }

    [Fact]
    public void Load_Missing_IsEmptySnapshot()
    {
        var snap = new StateStore(Paths).Load("M2").Value;
        Assert.Null(snap.State);
        Assert.Null(snap.Hash);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("null")]
    [InlineData("""{"spec_id":"M2","status":"SOMETIMES"}""")]
    [InlineData("""{"spec_id":"M2","status":3}""")]
    [InlineData("""{"status":"DRAFT"}""")]
    [InlineData("""{"spec_id":"OTHER","status":"DRAFT"}""")]
    [InlineData("""{"version":99,"spec_id":"M2","status":"DRAFT"}""")]
    [InlineData("""{"version":0,"spec_id":"M2","status":"DRAFT"}""")]
    [InlineData("""{"spec_id":"M2","status":"DRAFT","tasks":[{"task_id":"../x"}]}""")]
    [InlineData("""{"spec_id":"M2","status":"DRAFT","tasks":[{"task_id":"CON"}]}""")]
    [InlineData("""{"spec_id":"M2","status":"DRAFT","tasks":[{"task_id":"T01"},{"task_id":"t01"}]}""")]
    [InlineData("""{"spec_id":"M2","status":"DRAFT","tasks":[null]}""")]
    [InlineData("""{"spec_id":"M2","status":"DRAFT","tasks":null}""")]
    public void Load_BadContent_IsInvalidState(string json)
    {
        Directory.CreateDirectory(Paths.StateDir);
        File.WriteAllText(Paths.StateFile("M2"), json);
        Assert.Equal(DeliveryCodes.InvalidState, new StateStore(Paths).Load("M2").Error.Code);
    }

    [Fact]
    public void Paths_Layout_IsUnderDotKodemancer()
    {
        var p = Paths;
        Assert.Equal(Path.Combine(_repo, ".kodemancer", "specs", "M2", "spec.md"), p.SpecFile("M2"));
        Assert.Equal(Path.Combine(_repo, ".kodemancer", "specs", "M2", "tasks", "T01.md"), p.TaskFile("M2", "T01"));
        Assert.Equal(Path.Combine(_repo, ".kodemancer", "state", "M2.json"), p.StateFile("M2"));
        Assert.Equal(Path.Combine(_repo, ".kodemancer", "state", "M2.spend.jsonl"), p.SpendFile("M2"));
        Assert.Equal(Path.Combine(_repo, ".kodemancer", "state", "M2.lock"), p.LockFile("M2"));
    }

    [Fact]
    public void Paths_InvalidId_Throws_DLV007() => Assert.Throws<ArgumentException>(() => Paths.TaskFile("M2", "../x"));

    [Fact]
    public void EnsureGitIgnore_LegacyAppContent_UpgradedWithSpecs_M2_19()
    {
        Directory.CreateDirectory(Paths.Root);
        File.WriteAllText(Paths.GitIgnore, "state/\nlogs/\n");
        Assert.True(Paths.EnsureGitIgnore().Value);
        Assert.Equal(DeliveryPaths.GitIgnoreContent, File.ReadAllText(Paths.GitIgnore));
        Assert.False(Paths.EnsureGitIgnore().Value);
    }

    [Fact]
    public void EnsureGitIgnore_Missing_WritesStateAndLogs_ThenLeavesExisting()
    {
        Assert.True(Paths.EnsureGitIgnore().Value);
        Assert.Equal("state/\nlogs/\nspecs/\n", File.ReadAllText(Paths.GitIgnore));
        File.WriteAllText(Paths.GitIgnore, "custom\n");
        Assert.False(Paths.EnsureGitIgnore().Value);
        Assert.Equal("custom\n", File.ReadAllText(Paths.GitIgnore));
    }

    [Fact]
    public void Load_StateWrittenBeforePhase_LoadsWithNullPhase()
    {
        // M3-03: the shape M2 wrote (no "phase" field) still loads; the board then maps by status alone.
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.StateFile("M2"))!);
        File.WriteAllText(Paths.StateFile("M2"), """
            {"version":1,"spec_id":"M2","status":"IN_PROGRESS","delivering":true,
             "tasks":[{"task_id":"T01","status":"IN_REVIEW","attempts":1,"tested_sha":"abc"},{"task_id":"T02"}]}
            """);

        var loaded = new StateStore(Paths).Load("M2");

        Assert.True(loaded.IsSuccess, loaded.ToString());
        Assert.All(loaded.Value.State!.Tasks, t => Assert.Null(t.Phase));
        Assert.Equal(DeliveryTaskStatus.InReview, loaded.Value.State!.Tasks[0].Status);
    }

    [Fact]
    public void Save_Phase_RoundTripsAsUpperCaseString()
    {
        var store = new StateStore(Paths);
        var state = SampleState() with { Tasks = [new TaskState { TaskId = "T01", Status = DeliveryTaskStatus.InProgress, Phase = TaskPhase.Proving }] };

        Assert.True(store.Save(state, null).IsSuccess);

        Assert.Contains("\"phase\": \"PROVING\"", File.ReadAllText(Paths.StateFile("M2")), StringComparison.Ordinal);
        Assert.Equal(TaskPhase.Proving, store.Load("M2").Value.State!.Tasks[0].Phase);
    }

    [Fact]
    public void Hash_IsLowerHexSha256OfBytes()
    {
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", AtomicFile.Hash(Encoding.ASCII.GetBytes("abc")));
    }
}
