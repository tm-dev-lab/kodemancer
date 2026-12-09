using System.Globalization;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// LTP-063: memory and process caps for every process tree started for a project. A project
/// setting may lower a cap but never raise or disable it (<see cref="Lower"/>).
/// </summary>
public sealed record ResourceLimits
{
    public const long MiB = 1024 * 1024;

    /// <summary>Floor of the derived memory cap.</summary>
    public const long MemoryFloorBytes = 512 * MiB;

    /// <summary>Memory cap when total RAM cannot be read.</summary>
    public const long UnknownRamMemoryBytes = 4096 * MiB;

    public const int MinProcesses = 1024;

    public const int MaxProcessesCap = 4096;

    public ResourceLimits(long memoryBytes, int maxProcesses)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memoryBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxProcesses);
        MemoryBytes = memoryBytes;
        MaxProcesses = maxProcesses;
    }

    /// <summary>Cap on the committed memory of the whole tree.</summary>
    public long MemoryBytes { get; }

    /// <summary>Cap on the number of live processes in the tree.</summary>
    public int MaxProcesses { get; }

    public long MemoryMiB => MemoryBytes / MiB;

    /// <summary>Half of total RAM rounded down to MiB, floor 512 MiB, 4 GiB when unknown; processes = MiB × 1 clamped to 1024..4096.</summary>
    public static ResourceLimits FromTotalRam(long? totalRamBytes)
    {
        var memory = totalRamBytes is > 0 ? Math.Max(MemoryFloorBytes, totalRamBytes.Value / 2 / MiB * MiB) : UnknownRamMemoryBytes;
        var processes = (int)Math.Clamp(memory / MiB, MinProcesses, MaxProcessesCap);
        return new ResourceLimits(memory, processes);
    }

    /// <summary>Derived from this machine's RAM as the runtime sees it.</summary>
    public static ResourceLimits ForThisMachine()
    {
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return FromTotalRam(total > 0 ? total : null);
    }

    /// <summary>Applies a project override: each value only lowers its cap; null or non-positive values are ignored.</summary>
    public ResourceLimits Lower(long? memoryBytes, int? maxProcesses) => new(
        memoryBytes is > 0 ? Math.Min(MemoryBytes, memoryBytes.Value) : MemoryBytes,
        maxProcesses is > 0 ? Math.Min(MaxProcesses, maxProcesses.Value) : MaxProcesses);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"memory {MemoryMiB} MiB, {MaxProcesses} processes");
}
