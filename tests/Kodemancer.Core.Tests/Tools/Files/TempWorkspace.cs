using System.Text;
using System.Text.Json;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Tools.Files;

/// <summary>A throwaway workspace under TMPDIR (set per run by scripts/test.sh), deleted on dispose.</summary>
internal sealed class TempWorkspace : IDisposable
{
    public TempWorkspace()
    {
        Parent = Path.Combine(Path.GetTempPath(), "km-tools-" + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(Parent, "ws");
        Outside = Path.Combine(Parent, "outside");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Outside);
        File.WriteAllText(Path.Combine(Outside, "secret.txt"), "top secret");
        Context = ToolContext.ForWorkspace(Root);
        Registry = new ToolRegistry(FileTools.All());
    }

    public string Parent { get; }

    public string Root { get; }

    public string Outside { get; }

    public ToolContext Context { get; }

    public ToolRegistry Registry { get; }

    public string PathOf(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public void Write(string rel, string text) => WriteBytes(rel, Encoding.UTF8.GetBytes(text));

    public void WriteBytes(string rel, byte[] bytes)
    {
        var full = PathOf(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    public string Read(string rel) => Encoding.UTF8.GetString(File.ReadAllBytes(PathOf(rel)));

    public Task<ToolOutput> Run(string tool, object args) =>
        Registry.ExecuteAsync(tool, JsonSerializer.Serialize(args), Context, CancellationToken.None);

    public Task<ToolOutput> RunJson(string tool, string json) =>
        Registry.ExecuteAsync(tool, json, Context, CancellationToken.None);

    /// <summary>Creates a symlink; false when the OS refuses (e.g. Windows without the privilege).</summary>
    public static bool TryLink(string link, string target, bool directory)
    {
        try
        {
            if (directory)
            {
                Directory.CreateSymbolicLink(link, target);
            }
            else
            {
                File.CreateSymbolicLink(link, target);
            }
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Parent, recursive: true);
        }
        catch (IOException)
        {
            // scripts/test.sh removes the whole run TMPDIR anyway.
        }
    }
}
