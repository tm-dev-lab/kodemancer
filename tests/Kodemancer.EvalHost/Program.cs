using Kodemancer.Cli;
using Kodemancer.Core.Models;
using Kodemancer.Hosting;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.EvalHost;

/// <summary>
/// M2-14 test-only host. <c>check &lt;file&gt;...</c> is the fixture's proof tool (each file exists in the working folder and
/// is not <see cref="DeliveryScript.Broken"/>); <c>--version</c> is its probe. <c>deliver &lt;repo&gt; &lt;spec&gt; &lt;config&gt;
/// &lt;local-data&gt;</c> runs the real CLI <c>deliver</c> with the keyed fake backend, so the eval can kill it at any time.
/// </summary>
public static class Program
{
    public const string VersionLine = "kodemancer-eval-check 1";

    public static readonly DeliveryScript Script = new("T2", "T4");

    public static async Task<int> Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is ["--version"])
        {
            Console.WriteLine(VersionLine);
            return 0;
        }
        if (args is ["check", .. var files] && files.Length > 0)
            return Check(files);
        if (args is not ["deliver", var repo, var spec, var config, var localData])
        {
            Console.Error.WriteLine("usage: check <file>... | --version | deliver <repo> <spec> <config> <local-data>");
            return 2;
        }
        return await CliApp.RunAsync(["deliver", spec, "--repo", repo, "--config", config], Host(Console.Out, Console.Error, localData),
            CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>The CLI host of the eval: the keyed fake for every tier, a fake key store, worktrees under <paramref name="localData"/>.</summary>
    public static CliHost Host(TextWriter output, TextWriter error, string localData, Action<string>? crashPoint = null,
        Func<IModelBackend>? backend = null) => new()
    {
        Out = output,
        Err = error,
        Input = new NoInput(),
        GetEnv = Environment.GetEnvironmentVariable,
        Credentials = new AnyKey(),
        BackendOverride = _ => backend?.Invoke() ?? Script.Backend(),
        LocalDataRoot = localData,
        CrashPoint = crashPoint,
        // M3-27: never the real models.dev, never the user's data folder: offline, under the eval's local data.
        CatalogFolder = Path.Combine(localData, "catalog"),
        CatalogHandler = new FakeCatalogHandler().Factory,
    };

    private static int Check(string[] files)
    {
        var failed = 0;
        foreach (var file in files)
        {
            var ok = File.Exists(file) && File.ReadAllText(file).Trim() != DeliveryScript.Broken;
            Console.WriteLine(ok ? $"ok {file}" : $"FAIL {file}: missing or {DeliveryScript.Broken}");
            failed += ok ? 0 : 1;
        }
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Unattended: nothing is ever typed (executor approvals park the task instead).</summary>
    private sealed class NoInput : IConsoleInput
    {
        public bool IsInteractive => false;

        public void DiscardPending()
        {
        }

        public Task<string?> ReadLineAsync(TimeSpan timeout, CancellationToken ct) => Task.FromResult<string?>(null);

        public string? ReadSecret() => null;
    }

    /// <summary>Every target holds a fake key built at runtime (never a real one; the backend is replaced anyway).</summary>
    private sealed class AnyKey : ICredentialStore
    {
        public string? Read(string target) => "sk-" + "test-" + new string('x', 16);

        public void Write(string target, string secret)
        {
        }

        public bool Delete(string target) => false;
    }
}
