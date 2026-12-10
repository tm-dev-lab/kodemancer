namespace Kodemancer.Core.Delivery;

/// <summary>
/// Spec and task id rule, checked before an id reaches a path, branch name or Git argument (DLV-007).
/// Stricter than DLV-007 on purpose: no <c>.</c> (so <c>&lt;id&gt;.json</c> and <c>&lt;id&gt;.spend.jsonl</c>
/// never collide and no id reads as a path component) and at most 64 characters (short Windows paths).
/// Ids become directory and file names, so Windows reserved device names (<c>CON</c>, <c>NUL</c>, <c>COM1</c>, ...)
/// are refused in any case; a trailing <c>.</c> or space, which Windows strips from names, is outside the charset.
/// </summary>
public static class DeliveryIds
{
    public const int MaxLength = 64;

    /// <summary>ASCII letters, digits, <c>-</c> and <c>_</c>; 1..64 characters; no leading <c>-</c>; not a device name.</summary>
    public static bool IsValid(string? id) =>
        id is { Length: > 0 and <= MaxLength }
        && id[0] != '-'
        && id.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_')
        && !IsReservedDeviceName(id);

    /// <summary>CON, PRN, AUX, NUL, COM0..COM9, LPT0..LPT9, case-insensitive (Windows opens the device, not a file).</summary>
    private static bool IsReservedDeviceName(string id) =>
        id.ToUpperInvariant() switch
        {
            "CON" or "PRN" or "AUX" or "NUL" => true,
            ['C', 'O', 'M', >= '0' and <= '9'] or ['L', 'P', 'T', >= '0' and <= '9'] => true,
            _ => false,
        };

    internal static string Require(string id, string paramName) =>
        IsValid(id) ? id : throw new ArgumentException($"invalid delivery id (DLV-007): '{id}'", paramName);
}
