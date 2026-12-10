using System.Text.Json;
using System.Text.Json.Serialization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Shell;

/// <summary>The app's own small files (recent projects, preferences), never inside a project.</summary>
public static class AppData
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <summary><paramref name="overrideDir"/> when given (the test harness), else the user's local app data.</summary>
    public static string Directory(string? overrideDir) =>
        overrideDir is { Length: > 0 }
            ? Path.GetFullPath(overrideDir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kodemancer", "app");

    /// <summary>Reads a JSON file; a missing file is the default, an unreadable or damaged one too (the caller is told).</summary>
    internal static (T Value, bool Damaged) Read<T>(string file, Func<T> fallback)
    {
        if (!File.Exists(file))
            return (fallback(), false);
        try
        {
            return (JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) ?? fallback(), false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return (fallback(), true);
        }
    }

    /// <summary>Writes through a temp file and a replace, so a crash never leaves half a file.</summary>
    internal static Result<bool, PresentationError> Write<T>(string file, T value)
    {
        // The app is the only writer of these files: replace whatever is there now (its hash, or "missing").
        var current = AtomicFile.Read(file);
        if (!current.IsSuccess)
            return new PresentationError(current.Error.Code, $"{file}: {current.Error.Detail}");
        var written = AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(value, Json), current.Value.Hash);
        return written.IsSuccess ? true : new PresentationError(written.Error.Code, $"{file}: {written.Error.Detail}");
    }
}

/// <summary>
/// The user's display preferences: theme (dark by default, owner Q2) and the reduced-motion switch (premium bar 2).
/// Settings (M3-15) edits them; M3-05 reads them and honours <c>--theme</c> and <c>--reduced-motion</c>.
/// </summary>
public sealed record AppPreferences(ThemeChoice Theme = ThemeChoice.Dark, bool ReducedMotion = false)
{
    public const string FileName = "preferences.json";

    public static AppPreferences Load(string dataDir) => AppData.Read(Path.Combine(dataDir, FileName), () => new AppPreferences()).Value;

    public Result<bool, PresentationError> Save(string dataDir) => AppData.Write(Path.Combine(dataDir, FileName), this);

    /// <summary>What this run uses: the command line wins over the saved preference.</summary>
    public AppPreferences With(LaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return this with { Theme = options.Theme ?? Theme, ReducedMotion = options.ReducedMotion ?? ReducedMotion };
    }
}
