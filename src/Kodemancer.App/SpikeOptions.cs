namespace Kodemancer.App;

/// <summary>Command line of the spike: <c>--out &lt;dir&gt;</c> (else KODEMANCER_SPIKE_OUT, else %TEMP%).</summary>
public sealed record SpikeOptions(string OutDir)
{
    public static SpikeOptions Current { get; } = Parse(Environment.GetCommandLineArgs());

    private static SpikeOptions Parse(string[] args)
    {
        var index = Array.IndexOf(args, "--out");
        var dir = index >= 0 && index + 1 < args.Length
            ? args[index + 1]
            : Environment.GetEnvironmentVariable("KODEMANCER_SPIKE_OUT")
              ?? Path.Combine(Path.GetTempPath(), "kodemancer-spike");
        Directory.CreateDirectory(dir);
        return new SpikeOptions(dir);
    }
}
