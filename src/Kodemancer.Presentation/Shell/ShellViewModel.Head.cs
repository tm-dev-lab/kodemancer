namespace Kodemancer.Presentation.Shell;

/// <summary>The branch the title bar shows while a project opens (moved out of ShellViewModel.cs to keep it under ~400 lines).</summary>
public sealed partial class ShellViewModel
{
    /// <summary>The branch named by <c>.git/HEAD</c>, read before the first snapshot so the title bar shows it while opening (S5).</summary>
    public static string? HeadBranch(string root)
    {
        var head = Path.Combine(root, ".git", "HEAD");
        try
        {
            if (!File.Exists(head))
                return null;
            var text = File.ReadAllText(head).Trim();
            const string prefix = "ref: refs/heads/";
            return text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // the snapshot reads it properly a moment later
        }
    }
}
