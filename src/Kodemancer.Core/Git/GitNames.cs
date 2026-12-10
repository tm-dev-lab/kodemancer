using Kodemancer.Core.Delivery;
using LibGit2Sharp;

namespace Kodemancer.Core.Git;

/// <summary>
/// Validation of every value that comes from data before it reaches a path, ref or Git call (DLV-007).
/// Spec and task ids use <see cref="DeliveryIds.IsValid"/>; refs must be full names under <c>refs/</c>.
/// </summary>
public static class GitNames
{
    /// <summary>
    /// A full ref name: starts with <c>refs/</c>, is well formed for Git (no <c>..</c>, <c>@{</c>, control
    /// characters, <c>.lock</c> suffix...), and no component starts with <c>-</c> or <c>.</c> (DLV-007).
    /// </summary>
    public static bool IsValidRefName(string? name) =>
        name is { Length: > 5 }
        && name.StartsWith("refs/", StringComparison.Ordinal)
        && name.Split('/').All(c => c.Length > 0 && c[0] != '-' && c[0] != '.')
        && Reference.IsValidName(name);

    /// <summary>A full SHA-1 in lowercase hex (40 characters); abbreviations and revision syntax are refused.</summary>
    public static bool IsValidSha(string? sha) =>
        sha is { Length: 40 } && sha.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>How repository paths compare (DLV-089): case-insensitive on Windows, ordinal elsewhere.</summary>
    public static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static GitError? CheckRef(string? name) =>
        IsValidRefName(name) ? null : new GitError(GitCodes.InvalidArgument, $"invalid ref name (DLV-007): '{name}'");

    internal static GitError? CheckSha(string? sha, string what) =>
        IsValidSha(sha) ? null : new GitError(GitCodes.InvalidArgument, $"invalid {what} SHA (DLV-007): '{sha}'");

    internal static GitError? CheckId(string? id, string what) =>
        DeliveryIds.IsValid(id) ? null : new GitError(GitCodes.InvalidArgument, $"invalid {what} id (DLV-007): '{id}'");
}
