using System.Security.Cryptography;
using System.Text;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Hosting;

/// <summary>
/// The project's command settings (allowed/denied commands, "always" decisions) live with the user's config,
/// never in the repo: <c>&lt;config dir&gt;/projects/&lt;sha256(repo)[16]&gt;.commands.json</c>.
/// </summary>
public static class ProjectPolicy
{
    public static IPolicyStore StoreFor(HostContext host, string repo)
    {
        if (FileFor(host, repo) is not { } file)
        {
            return new InMemoryPolicyStore(CommandPolicy.Empty);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return new FilePolicyStore(file);
    }

    /// <summary>The project's command settings file, or null when the config folder is unknown.</summary>
    public static string? FileFor(HostContext host, string repo)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(repo);
        if (HostPaths.ConfigDirectory(host) is not { } dir)
        {
            return null;
        }
        // M3-15: one key per folder however it is spelled: Git's working directory ends with a separator, the app's project
        // root does not; without this the app's lists and limits went to a file the runs never read.
        var trimmed = repo.TrimEnd('/', '\\');
        var folder = trimmed.Length == 0 || trimmed.EndsWith(':') ? repo : trimmed;
        var key = host.IsWindows ? folder.ToUpperInvariant() : folder;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return Path.Combine(dir, "projects", hash + ".commands.json");
    }
}

/// <summary>The project's settings with the mode given by the caller (when given) in force.</summary>
public sealed class ModeOverrideStore(IPolicyStore inner, PermissionMode? mode) : IPolicyStore
{
    public PolicyLoad Load()
    {
        var load = inner.Load();
        return mode is { } m && load.Warning is null ? load with { Policy = load.Policy with { Mode = m } } : load;
    }

    public bool TryAddAllowed(string pattern) => inner.TryAddAllowed(pattern);
}
