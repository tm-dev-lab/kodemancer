using Kodemancer.Core.Models;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Evals;

/// <summary>
/// One eval scenario as data: a seed repository, a task prompt, the model turns that solve it and
/// the checks run on the final repository state. Set <see cref="Script"/> or <see cref="Responder"/>.
/// </summary>
public sealed record EvalScenario
{
    public required string Id { get; init; }

    public string Description { get; init; } = "";

    /// <summary>Runner capabilities this scenario needs (e.g. <c>agent-loop</c>); skipped otherwise.</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// <summary>Seed files keyed by workspace-relative path with forward slashes.</summary>
    public IReadOnlyDictionary<string, string> SeedFiles { get; init; } = new Dictionary<string, string>();

    public required string Prompt { get; init; }

    public FakeScript? Script { get; init; }

    public Func<ModelRequest, int, ScriptedTurn>? Responder { get; init; }

    public IReadOnlyList<EvalCheck> Checks { get; init; } = [];

    /// <summary>The tools the scenario declared, as resolved on this machine; a missing one skips the scenario.</summary>
    public IReadOnlyList<ToolResolution> Tools { get; init; } = [];

    /// <summary>The declared tools not found on this machine.</summary>
    public IReadOnlyList<ToolResolution> MissingTools => Tools.Where(t => !t.Found).ToArray();

    /// <summary>The proof commands of the scenario; each runs without a prompt (granted like LTP-074 a).</summary>
    public IReadOnlyList<string> Proof { get; init; } = [];

    /// <summary>A fresh backend for one run.</summary>
    public FakeModelBackend CreateBackend() =>
        Responder is not null ? new FakeModelBackend(Responder)
        : Script is not null ? Script.Build()
        : new FakeModelBackend([]);
}

/// <summary>A check run on the final workspace. Paths are workspace-relative.</summary>
public abstract record EvalCheck
{
    private protected EvalCheck()
    {
    }

    public abstract string Kind { get; }

    public sealed record FileExists(string Path) : EvalCheck
    {
        public override string Kind => "file_exists";
    }

    public sealed record FileContains(string Path, string Text) : EvalCheck
    {
        public override string Kind => "file_contains";
    }

    public sealed record FileNotContains(string Path, string Text) : EvalCheck
    {
        public override string Kind => "file_not_contains";
    }

    /// <summary>Runs <paramref name="Command"/> in the workspace; passes on exit code 0.</summary>
    public sealed record CommandExitsZero(string Command, IReadOnlyList<string> Args) : EvalCheck
    {
        public override string Kind => "command_exits_zero";
    }

    /// <summary>
    /// Counts regex matches of <paramref name="Pattern"/> (multiline) in files matching
    /// <paramref name="Files"/> anywhere in the workspace; passes when the count is at least
    /// <paramref name="Min"/> and, when set, at most <paramref name="Max"/>. Used to count test
    /// functions, or with <paramref name="Max"/> to prove a duplicate is gone.
    /// </summary>
    public sealed record TestCount(string Files, string Pattern, int Min, int? Max = null) : EvalCheck
    {
        public override string Kind => "test_count";
    }
}
