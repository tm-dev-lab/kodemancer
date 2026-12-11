using System.Text.Json;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Git;
using Kodemancer.Testing.Fakes;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Intake;

/// <summary>M3-23 test support: a checked-out repository with code and notes, and the fake Deep model (never a real one).</summary>
internal sealed class IntakeFixture : IDisposable
{
    private readonly GitFixture _git = new();

    public IntakeFixture(IReadOnlyDictionary<string, string>? files = null)
    {
        Repo = _git.Init("ledgerly");
        GitFixture.Seed(Repo, files ?? new Dictionary<string, string>
        {
            ["README.md"] = "# ledgerly\nRun `make check` to test.\n",
            ["Makefile"] = "check:\n\techo ok\n",
            ["api/server.src"] = "serve\n",
            ["api/routes.src"] = "routes\n",
            ["web/app.src"] = "app\n",
            ["AGENTS.md"] = "Use the shared error format.\n",
        });
        Root = Repo.Info.WorkingDirectory.TrimEnd(Path.DirectorySeparatorChar);
    }

    public Repository Repo { get; }

    public string Root { get; }

    public static readonly ModelPricing Price = new(3m, 15m);

    public static ResolvedModel Model(IModelBackend backend, ModelPricing? pricing) =>
        new(Tier.Deep, "claude", "deep-model", null, ProtocolFamily.ChatCompletions, "lab", backend)
        {
            Entry = new CatalogModel("lab", "deep-model", ProtocolFamily.ChatCompletions, 200_000, 8_000, pricing, new ModelCapabilities(true, false, false, true)),
        };

    public static ScriptedTurn Call(string name, object args, Usage? usage = null) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, name, JsonSerializer.Serialize(args))], usage);

    public static object Profile(object? question = null) => new
    {
        what_it_is = "A ledger for small shops.",
        layout = "api/ holds the server; web/ the browser part.",
        steps = new[] { new { label = "Run the tests", command = "make check" } },
        build_notes = "",
        conventions = "Errors follow one shared format.",
        commands = new[] { "make check" },
        notes = new[] { new { path = "AGENTS.md", holds = "error format" } },
        question,
    };

    public void Dispose()
    {
        Repo.Dispose();
        _git.Dispose();
    }
}
