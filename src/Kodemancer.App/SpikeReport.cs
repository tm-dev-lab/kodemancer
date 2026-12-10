using System.Text.Json;

namespace Kodemancer.App;

/// <summary>
/// Collects one entry per probe and writes <c>app-report.json</c>. Each probe runs on its own: a failure is recorded
/// with its exception (a measurement, not a crash) and the next probe still runs.
/// </summary>
public sealed class SpikeReport(string outDir)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Dictionary<string, object?> _entries = [];

    public bool HasErrors { get; private set; }

    public void Set(string key, object? value) => _entries[key] = value;

    public void Run(string key, Func<object?> probe)
    {
        try
        {
            _entries[key] = probe();
        }
        catch (Exception ex)
        {
            RecordError(key, ex);
        }
    }

    public async Task RunAsync(string key, Func<Task<object?>> probe)
    {
        try
        {
            _entries[key] = await probe();
        }
        catch (Exception ex)
        {
            RecordError(key, ex);
        }
    }

    public void Write() =>
        File.WriteAllText(Path.Combine(outDir, "app-report.json"), JsonSerializer.Serialize(_entries, JsonOptions));

    public static void WriteCrash(string outDir, string source, Exception? ex) =>
        File.AppendAllText(Path.Combine(outDir, "app-crash.txt"), $"[{source}] {ex}{Environment.NewLine}");

    public void RecordError(string key, Exception ex)
    {
        HasErrors = true;
        _entries[key] = new Dictionary<string, object?>
        {
            ["error"] = $"{ex.GetType().FullName}: {ex.Message}",
            ["hresult"] = $"0x{ex.HResult:X8}",
            ["stack"] = ex.StackTrace,
        };
    }
}
