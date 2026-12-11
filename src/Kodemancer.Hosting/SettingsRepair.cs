using System.Globalization;
using System.Text.Json;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Hosting;

/// <summary>The settings files a damaged copy can be set aside for (M3-36).</summary>
public enum SettingsFileKind
{
    /// <summary>The AI services file (<c>config.json</c>), shared by every project.</summary>
    AiServices,

    /// <summary>The project's spending limits (<c>.settings.json</c>, <see cref="ProjectSettingsStore"/>).</summary>
    Limits,

    /// <summary>The project's command lists (<c>.commands.json</c>, <see cref="ProjectPolicy"/>).</summary>
    Commands,
}

/// <summary>One damaged settings file set aside: the file, now reset to its defaults, and the copy kept next to it.</summary>
public sealed record SettingsReset(SettingsFileKind Kind, string File, string Copy);

/// <summary>
/// M3-36 (owner, 2026-12-11; audit B16d): a settings file that is damaged (its bytes are not a settings file: not JSON, not an
/// object, or values the store refuses) is copied aside, never deleted, and reset to its defaults, and the person is told in one
/// plain line. Only damage is repaired: a file that cannot be read (locked, no access) is left as it is, and so is one whose
/// JSON is whole but names something the loader does not know (a service of a newer version, a missing key: that is not damage).
/// The reset removes the file only if it still holds the bytes that were judged damaged, so a file rewritten meanwhile by another
/// window is kept. The defaults are the owner's: no AI service yet, no spending limit, no saved command (TO CONFIRM WITH THE
/// OWNER for the limits and the commands, Decision Log). The copy is <c>&lt;file&gt;.damaged-&lt;UTC time&gt;</c>; while the file
/// has not been saved again since, <see cref="WasReset"/> says so, so the line outlives the reset.
/// </summary>
public static class SettingsRepair
{
    public const string CopyMarker = ".damaged-";

    private const string Stamp = "yyyyMMdd'T'HHmmssfff'Z'";

    /// <summary>Every damaged settings file of this computer and of <paramref name="repo"/> (when given), set aside and reset.</summary>
    public static IReadOnlyList<SettingsReset> Repair(HostContext host, string? configPath, string? repo, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(host);
        var done = new List<SettingsReset>();
        Add(done, SettingsFileKind.AiServices, ConfigFile(host, configPath), NotAnObject, null, now);
        if (repo is not null)
        {
            // Review F-01/F-02: the limits and the command lists are rebuilt from what still reads, never simply dropped.
            Add(done, SettingsFileKind.Limits, ProjectSettingsStore.FileFor(host, repo), b => NotAnObject(b) || !ProjectSettingsStore.Parses(b),
                b => ProjectSettingsStore.Salvage(b).Bytes, now);
            Add(done, SettingsFileKind.Commands, ProjectPolicy.FileFor(host, repo), NotAnObject, CommandsSalvage.Rebuild, now);
        }
        return done;
    }

    /// <summary>The AI services file: <paramref name="configPath"/>, or the user's.</summary>
    public static string? ConfigFile(HostContext host, string? configPath)
    {
        ArgumentNullException.ThrowIfNull(host);
        return configPath is null ? HostPaths.DefaultConfigFile(host) : Path.GetFullPath(configPath, host.CurrentDirectory);
    }

    private static void Add(List<SettingsReset> done, SettingsFileKind kind, string? file, Func<byte[], bool> damaged, Func<byte[], byte[]>? rebuild,
        DateTimeOffset now)
    {
        if (file is not null && ResetIfDamaged(kind, file, damaged, now, rebuild) is { } reset)
            done.Add(reset);
    }

    /// <summary>
    /// The file copied aside when <paramref name="damaged"/> says its bytes are not a settings file, then replaced by
    /// <paramref name="rebuild"/>'s bytes in one atomic write (or removed, without one); null otherwise.
    /// </summary>
    public static SettingsReset? ResetIfDamaged(SettingsFileKind kind, string file, Func<byte[], bool> damaged, DateTimeOffset now,
        Func<byte[], byte[]>? rebuild = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(damaged);
        var read = AtomicFile.Read(file);
        if (!read.TryGetValue(out var snapshot) || !snapshot.Exists || !damaged(snapshot.Bytes))
            return null; // unreadable (locked, no access) is not damage: left as it is
        var copy = UniqueCopy(file, now);
        if (!AtomicFile.Write(copy, snapshot.Bytes, null).IsSuccess)
            return null; // no copy, no reset: nothing of the person's is ever lost
        try
        {
            if (rebuild is not null)
                return AtomicFile.Write(file, rebuild(snapshot.Bytes), snapshot.Hash).IsSuccess
                    ? new SettingsReset(kind, file, copy)
                    : null; // rewritten meanwhile by another window: kept (the copy stays as a record)
            var again = AtomicFile.Read(file);
            if (!again.TryGetValue(out var now2) || !now2.Exists || now2.Hash != snapshot.Hash)
                return null; // rewritten meanwhile by another window: kept (the copy stays as a record)
            File.Delete(file);
            return new SettingsReset(kind, file, copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"damaged settings file {file} was copied to {copy} but not reset: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// True while <paramref name="file"/> is reset and not saved again: the latest damaged copy next to it was written after the file, or the
    /// file is gone. Saving the file again (a new service, new limits, a command added) ends the line.
    /// </summary>
    public static bool WasReset(string? file)
    {
        if (file is null || Path.GetDirectoryName(file) is not { } dir || !Directory.Exists(dir))
            return false;
        try
        {
            var copies = Directory.EnumerateFiles(dir, Path.GetFileName(file) + CopyMarker + "*").ToList();
            if (copies.Count == 0)
                return false;
            var copied = copies.Max(File.GetLastWriteTimeUtc); // the file system's clock on both sides, never the app's
            return !File.Exists(file) || File.GetLastWriteTimeUtc(file) <= copied;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"settings folder {dir} could not be read: {ex.Message}");
            return false;
        }
    }

    /// <summary>Not a JSON object: what every settings file is (a byte order mark is allowed).</summary>
    public static bool NotAnObject(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            var span = bytes.AsSpan();
            if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
                span = span[3..];
            using var doc = JsonDocument.Parse(span.ToArray(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.ValueKind != JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static string UniqueCopy(string file, DateTimeOffset now)
    {
        var at = now.UtcDateTime;
        string copy;
        while (File.Exists(copy = file + CopyMarker + at.ToString(Stamp, CultureInfo.InvariantCulture)))
            at = at.AddMilliseconds(1);
        return copy;
    }
}
