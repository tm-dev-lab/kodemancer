using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;

namespace Kodemancer.Hosting.Tests;

/// <summary>
/// M3-22b: the task's log file as a person (or support) opens it: one JSONL file per task per run, shared by the runner and the
/// task's sessions, every text redacted (LTP-077, DLV-048), bounded with a clear truncation marker.
/// </summary>
public class TaskLogsTests
{
    /// <summary>Key-shaped, built at runtime (never a literal secret in the source).</summary>
    private static readonly string Key = "sk-" + "test" + Guid.NewGuid().ToString("N")[..16];

    private static List<JsonElement> Lines(string path) =>
        File.ReadAllLines(path).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();

    private static LoopEvent.ToolCalled Command(string args, string output) =>
        new("c1", "run_command", LogTail.Summary(args), LoopEvent.ToolCalled.Ok, null, 1600, new CommandFacts(1, "exited", 1500), LogTail.Of(output));

    [Fact]
    public void Write_RunnerAndSessionLines_OneFilePerTaskInOrder_M3_22b()
    {
        using var box = new HostingSandbox();
        var logs = new TaskLogs(new DeliveryPaths(box.Repo));
        var session = SessionLogs.LoopEvents(logs.For("S1", "T01"));

        logs.Write(new TaskLogEntry("S1", "T01", TaskLogTypes.SetupSkipped, [("why", TaskLogCodes.InputsMissing)]));
        logs.For("S1", "T01").Write("session_start", ("role", "executor"));
        session(Command("{\"command\":\"npm test\"}", "exit: 1\nFAIL one.test.ts"));
        logs.Write(new TaskLogEntry("S1", "T01", TaskLogTypes.Blocked, [("code", "tests_failed"), ("detail", "the proof failed twice")]));
        logs.Write(new TaskLogEntry("S1", "T02", TaskLogTypes.SetupSkipped, [("why", TaskLogCodes.InputsUnchanged)]));

        var file = Assert.Single(Directory.GetFiles(Path.Combine(box.Repo, ".kodemancer", "logs", "S1", "T01"), "*.jsonl"));
        var lines = Lines(file);
        Assert.Equal(["setup_skipped", "session_start", "tool_call", "blocked"], lines.Select(l => l.GetProperty("type").GetString()));
        var call = lines[2];
        Assert.Equal("run_command", call.GetProperty("tool").GetString());
        Assert.Equal("ok", call.GetProperty("outcome").GetString());
        Assert.Equal(1, call.GetProperty("exit_code").GetInt32());
        Assert.Equal(1500, call.GetProperty("duration_ms").GetInt64());
        Assert.Contains("FAIL one.test.ts", call.GetProperty("output_tail").GetString(), StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(Path.Combine(box.Repo, ".kodemancer", "logs", "S1", "T02"), "*.jsonl"));
    }

    [Fact]
    public void Write_KeyInToolArgumentsAndCommandOutput_NeverReachesTheFile_LTP077_DLV048()
    {
        using var box = new HostingSandbox();
        var logs = new TaskLogs(new DeliveryPaths(box.Repo));
        var output = string.Join('\n', Enumerable.Range(1, 100).Select(i => "line " + i)) + "\nnpm ERR! token " + Key + "\n";

        SessionLogs.LoopEvents(logs.For("S1", "T01"))(Command("{\"command\":\"npm whoami --token=" + Key + "\"}", output));
        // A runner line with raw text: the file writer redacts it as well.
        logs.Write(new TaskLogEntry("S1", "T01", TaskLogTypes.CommandRun, [("command", "npm publish --token " + Key), ("output_tail", "auth " + Key)]));
        logs.For("S1", "T01").Write("permission_requested", ("command", "curl -H \"Authorization: Bearer " + Key + "\""));

        var text = File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(box.Repo, ".kodemancer", "logs", "S1", "T01"))));
        Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Key[..10], text, StringComparison.Ordinal); // no fragment either
        Assert.Contains("[REDACTED]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_PastTheLimit_OneTruncationMarkerThenOnlyTheStopLines_M3_22b()
    {
        using var box = new HostingSandbox();
        var log = SessionLog.Create(Path.Combine(box.Root, "logs"), maxBytes: 2048);
        var tail = new string('x', 300);

        for (var i = 0; i < 20; i++)
            log.Write("tool_call", ("tool", "read_file"), ("output_tail", tail));
        log.Write("blocked", ("code", "tests_failed"), ("detail", "the proof failed twice"));
        log.Write("tool_call", ("tool", "read_file"));
        log.Write("session_end", ("end", "Blocked"));

        var types = Lines(log.Path!).Select(l => l.GetProperty("type").GetString()).ToList();
        Assert.Single(types, t => t == SessionLog.TruncatedType);
        Assert.True(types.IndexOf(SessionLog.TruncatedType) < types.IndexOf("blocked"));
        Assert.Equal(["blocked", "session_end"], types.SkipWhile(t => t != SessionLog.TruncatedType).Skip(1));
        Assert.InRange(new FileInfo(log.Path!).Length, 1, 2048 + SessionLog.ReserveBytes);
    }

    [Fact]
    public void Write_AfterTheMarker_SmallLinesThatStillFit_AreDroppedToo_M3_22b()
    {
        using var box = new HostingSandbox();
        var log = SessionLog.Create(Path.Combine(box.Root, "logs"), maxBytes: 2048);

        log.Write("tool_call", ("output_tail", new string('x', 1200)));
        log.Write("tool_call", ("output_tail", new string('y', 1200))); // crosses the limit: the marker, the line dropped
        log.Write("tool_call", ("tool", "read_file")); // small enough to fit, still dropped after the marker
        log.Write("run_end", ("end", "blocked"));

        var types = Lines(log.Path!).Select(l => l.GetProperty("type").GetString()).ToList();
        Assert.Equal(["tool_call", SessionLog.TruncatedType, "run_end"], types);
    }

    [Fact]
    public void Publish_PermissionEvents_LoggedRedactedAndPassedOn_M3_22b()
    {
        using var box = new HostingSandbox();
        var log = SessionLog.Create(Path.Combine(box.Root, "logs"));
        var inner = new RecordingEventSink();
        var sink = new LoggedPermissionSink(inner, log);
        var request = new PendingApproval("r1", "p", AgentRole.Developer, "T01", "npm publish --token " + Key, false, "dangerous") { Reason = "publishes a package" };

        sink.Publish(new PermissionRequested(request));
        sink.Publish(new PermissionResolved("p", "r1", ApprovalDecision.Deny, false, "the person said no"));

        var lines = Lines(log.Path!);
        Assert.Equal(["permission_requested", "permission_resolved"], lines.Select(l => l.GetProperty("type").GetString()));
        Assert.Equal("dangerous", lines[0].GetProperty("always_denied_reason").GetString());
        Assert.Equal("the person said no", lines[1].GetProperty("reason").GetString());
        Assert.DoesNotContain(Key, File.ReadAllText(log.Path!), StringComparison.Ordinal);
        Assert.Equal(2, inner.Events.Count);
    }

    [Fact]
    public void Write_FileKeepsFailing_StopsAfterTwoDroppedLinesAndReportsOnce_M3_22b()
    {
        using var box = new HostingSandbox();
        var failures = new List<string>();
        var opens = 0;
        var log = SessionLog.Create(Path.Combine(box.Root, "logs"), failures.Add, open: _ =>
        {
            opens++;
            throw new IOException("There is not enough space on the disk.");
        });

        for (var i = 0; i < 6; i++)
            log.Write("tool_call", ("step", i));

        var failure = Assert.Single(failures);
        Assert.Contains("2 lines in a row could not be written", failure, StringComparison.Ordinal);
        Assert.Equal(SessionLog.MaxDroppedLines * 4, opens); // each dropped line was tried 4 times; nothing after the stop
    }

    [Fact]
    public void Write_TaskLogFileRemoved_StopIsTracedThroughTheProductionWiring_M3_22b()
    {
        using var box = new HostingSandbox();
        var logs = new TaskLogs(new DeliveryPaths(box.Repo));
        var path = logs.For("S1", "T01").Path!;
        logs.Write(new TaskLogEntry("S1", "T01", TaskLogTypes.SetupSkipped, [("why", TaskLogCodes.InputsMissing)]));
        File.Delete(path);
        var traced = new Collecting();
        System.Diagnostics.Trace.Listeners.Add(traced);
        try
        {
            logs.Write(new TaskLogEntry("S1", "T01", TaskLogTypes.Blocked, [("code", "tests_failed")]));
            logs.Write(new TaskLogEntry("S1", "T01", TaskLogTypes.RunEnd, [("end", "blocked")]));
        }
        finally
        {
            System.Diagnostics.Trace.Listeners.Remove(traced);
        }

        Assert.Single(traced.Lines, l => l.Contains("session log stopped", StringComparison.Ordinal) && l.Contains(path, StringComparison.Ordinal));
        Assert.False(File.Exists(path));
    }

    private sealed class Collecting : System.Diagnostics.TraceListener
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                    return [.. _lines];
            }
        }

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            lock (_lines)
                _lines.Add(message ?? "");
        }
    }

    [Fact]
    public void Write_FileRemovedUnderTheLog_StopsAndReportsOnce_NotRecreated()
    {
        using var box = new HostingSandbox();
        var failures = new List<string>();
        var log = SessionLog.Create(Path.Combine(box.Root, "logs"), failures.Add);
        log.Write("session_start");
        File.Delete(log.Path!);

        log.Write("tool_call");
        log.Write("session_end");

        Assert.Single(failures);
        Assert.False(File.Exists(log.Path));
    }
}
