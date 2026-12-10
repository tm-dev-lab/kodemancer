namespace Kodemancer.Hosting.Tests;

/// <summary>In-memory Windows Credential Manager (M1-19): targets to secrets.</summary>
internal sealed class FakeCredentialStore : ICredentialStore
{
    public Dictionary<string, string> Items { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Read(string target) => Items.GetValueOrDefault(target);

    public void Write(string target, string secret) => Items[target] = secret;

    public bool Delete(string target) => Items.Remove(target);
}

/// <summary>
/// A sandbox for one Hosting test under TMPDIR (set per run by scripts/test.sh): a home with config and data folders
/// outside a repo folder. Deleted on dispose.
/// </summary>
internal sealed class HostingSandbox : IDisposable
{
    public HostingSandbox()
    {
        Root = Path.Combine(Path.GetTempPath(), "km-hosting-" + Guid.NewGuid().ToString("N"));
        Home = Path.Combine(Root, "home");
        Repo = Path.Combine(Root, "repo");
        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(Repo);
        Env["HOME"] = Home;
    }

    public string Root { get; }

    public string Home { get; }

    public string Repo { get; }

    public Dictionary<string, string> Env { get; } = new(StringComparer.Ordinal);

    /// <summary>The fake Credential Manager every context of this sandbox uses (M1-19).</summary>
    public FakeCredentialStore Keys { get; } = new();

    /// <summary>Stores a key under the default target of a connection, like <c>kodemancer key set</c>.</summary>
    public void SetKey(string connection, string key) => Keys.Write("Kodemancer/" + connection, key);

    /// <summary>A fake key built at runtime (never a literal secret in the source).</summary>
    public static string FakeKey { get; } = "sk-" + "ant-" + new string('x', 6) + Guid.NewGuid().ToString("N")[..12];

    public string ConfigPath => Path.Combine(Home, ".config", "kodemancer", "config.json");

    public string WriteConfig(string json, string? path = null)
    {
        path ??= ConfigPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    public const string AnthropicConfig =
        """
        {
          "connections": [
            { "id": "claude", "protocol": "anthropic" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1" }
          ],
          "tiers": {
            "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
            "fast": { "connection": "openai", "model": "gpt-5-mini" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true }
        }
        """;

    public HostContext Context(bool windows = false, bool noCredentialStore = false) => new()
    {
        Credentials = noCredentialStore ? null : Keys,
        GetEnv = name => Env.GetValueOrDefault(name),
        IsWindows = windows,
        CurrentDirectory = Root,
    };

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                // Git objects are read-only on Windows: Directory.Delete refuses them (as in the CLI's sandbox).
                foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                {
                    if (new FileInfo(f).LinkTarget is null)
                        File.SetAttributes(f, FileAttributes.Normal);
                }
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // scripts/test.sh removes the whole TMPDIR at the end anyway; said, never swallowed silently.
            Console.Error.WriteLine($"HostingSandbox: {Root} not removed: {e.Message}");
        }
    }
}
