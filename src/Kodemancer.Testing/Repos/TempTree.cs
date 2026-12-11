namespace Kodemancer.Testing.Repos;

/// <summary>
/// Deletes a test folder that may hold a Git repository: Git's object files are read-only on Windows. M3-30: on Windows a
/// file can stay open for a moment after the test (antivirus, the indexer, a read still finishing on the thread pool), so a
/// sharing violation is retried briefly before it fails the test.
/// </summary>
public static class TempTree
{
    private const int Attempts = 10;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    public static void Delete(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (!Directory.Exists(path))
                return;
            try
            {
                ClearReadOnly(path);
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < Attempts)
            {
                Thread.Sleep(Pause);
            }
        }
    }

    private static void ClearReadOnly(string path)
    {
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            if (File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(f, FileAttributes.Normal);
        }
    }
}
