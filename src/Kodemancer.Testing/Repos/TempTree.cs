namespace Kodemancer.Testing.Repos;

/// <summary>Deletes a test folder that may hold a Git repository: Git's object files are read-only on Windows.</summary>
public static class TempTree
{
    public static void Delete(string path)
    {
        if (!Directory.Exists(path))
            return;
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(path, recursive: true);
    }
}
