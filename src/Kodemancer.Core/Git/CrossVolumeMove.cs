using System.Security.Cryptography;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Core.Git;

/// <summary>
/// Directory move for detaching a nested <c>.git</c> (DLV-085 c). <c>Directory.Move</c> cannot cross volumes: a worktree under
/// <c>%LOCALAPPDATA%</c> on <c>C:</c> detaches into its admin dir inside a repository on <c>D:</c> (M2-02 note). When the move
/// fails with the source intact and the target absent, the folder is copied, the copy verified byte for byte, and only then
/// the source deleted. Links anywhere inside are refused before anything is written.
/// </summary>
internal static class CrossVolumeMove
{
    public static void Move(string source, string target, Action<string, string> move)
    {
        try
        {
            move(source, target);
        }
        catch (IOException ex) when (Directory.Exists(source) && !Directory.Exists(target) && !File.Exists(target))
        {
            System.Diagnostics.Trace.TraceInformation($"move failed ({ex.Message}); copying then deleting {source}");
            CopyThenDelete(source, target);
        }
    }

    private static void CopyThenDelete(string source, string target)
    {
        var files = new List<string>();
        var dirs = new List<string>();
        Collect(source, "", files, dirs); // throws on a link: nothing written yet
        try
        {
            Directory.CreateDirectory(target);
            foreach (var dir in dirs)
                Directory.CreateDirectory(Path.Combine(target, dir));
            foreach (var file in files)
                File.Copy(Path.Combine(source, file), Path.Combine(target, file));
            foreach (var file in files)
            {
                if (!Hash(Path.Combine(source, file)).AsSpan().SequenceEqual(Hash(Path.Combine(target, file))))
                    throw new IOException($"copy of '{file}' differs from its source");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The source is untouched: drop the partial copy (best effort) and report the original failure.
            try
            {
                WorktreeAdmin.DeleteFolder(target);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"partial copy left at {target}: {cleanup.Message}");
            }

            throw;
        }

        WorktreeAdmin.DeleteFolder(source);
    }

    private static void Collect(string root, string relative, List<string> files, List<string> dirs)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(Path.Combine(root, relative), "*", new EnumerationOptions { AttributesToSkip = 0 }))
        {
            if (WorktreeLayout.IsLink(entry))
                throw new IOException($"a link inside the nested .git: {entry}");
            var rel = Path.Combine(relative, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                dirs.Add(rel);
                Collect(root, rel, files, dirs);
            }
            else
            {
                files.Add(rel);
            }
        }
    }

    private static byte[] Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return SHA256.HashData(stream);
    }
}
