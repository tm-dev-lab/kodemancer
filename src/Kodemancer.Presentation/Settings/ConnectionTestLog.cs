using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Settings;

/// <summary>One connection's last test: what was tested (never the key) and how it answered.</summary>
/// <param name="Fingerprint">Protocol, address and key reference: a change to any of them makes the result stale.</param>
public sealed record ConnectionTestRecord(string ConnectionId, string Fingerprint, bool Ok, string Code, DateTimeOffset At);

/// <summary>
/// M3-15: "Works" survives a restart without a request on every page open (each test is a paid call). The last result per
/// connection lives in the app's data folder (<c>connection-tests.json</c>, beside the preferences), never in the config or a
/// project. A changed address, protocol or key reference makes it stale; saving a new key from the app forgets it.
/// </summary>
public sealed class ConnectionTestLog(string dataDir)
{
    public const string FileName = "connection-tests.json";

    // Review note 4: tests of several rows can end together (each on the pool); one read-change-write at a time, across every
    // instance (the scene services and the page each make one for the same file).
    private static readonly Lock Gate = new();

    private readonly string _file = Path.Combine(dataDir, FileName);

    public static string Fingerprint(ConnectionConfig connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return string.Join('|', connection.Protocol, connection.BaseUrl ?? string.Empty, connection.KeyRef ?? "none");
    }

    /// <summary>The last result still valid for <paramref name="connection"/>; null when none or stale.</summary>
    public ConnectionTestRecord? For(ConnectionConfig connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var fingerprint = Fingerprint(connection);
        return Read().FirstOrDefault(r => r.ConnectionId == connection.Id && r.Fingerprint == fingerprint);
    }

    /// <summary>Records a result (replacing the connection's earlier one); a failed save only loses the memory of it.</summary>
    public Result<bool, PresentationError> Record(ConnectionTestRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (Gate)
        {
            var kept = Read().Where(r => r.ConnectionId != record.ConnectionId).Append(record).ToList();
            return AppData.Write(_file, kept);
        }
    }

    /// <summary>Forgets a connection's result (a new key was saved, so the old answer says nothing about it).</summary>
    public Result<bool, PresentationError> Forget(string connectionId)
    {
        lock (Gate)
        {
            var all = Read();
            var kept = all.Where(r => r.ConnectionId != connectionId).ToList();
            return kept.Count == all.Count ? true : AppData.Write(_file, kept);
        }
    }

    /// <summary>Every recorded result (UI scenes seed their keys from it).</summary>
    public IReadOnlyList<ConnectionTestRecord> All() => Read();

    private List<ConnectionTestRecord> Read() => AppData.Read<List<ConnectionTestRecord>>(_file, () => []).Value;
}
