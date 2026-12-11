using System.Text.Json;
using System.Text.Json.Serialization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>What a consent covers: every feature of the project, or one feature.</summary>
public enum ConsentScope
{
    Project,
    Feature,
}

/// <summary>
/// M3-24 (0): the user's acceptance of the Autonomous consent dialog (mockup gap2/AutonomousConsent): who and when, what it
/// covers and the spending limit per feature they accepted. Without one, Autonomous is refused (<see cref="AutonomyCodes.ConsentMissing"/>).
/// </summary>
/// <param name="SpecId">The feature for <see cref="ConsentScope.Feature"/>; null for the project.</param>
/// <param name="SpendLimitUsd">
/// The optional spending limit per feature; null is no limit (owner, 2026-12-10: no limit by default, set one only if wanted).
/// </param>
public sealed record AutonomyConsent(ConsentScope Scope, string? SpecId, string AcceptedBy, DateTimeOffset AcceptedAt, decimal? SpendLimitUsd);

/// <summary>
/// M3-24 (0): the recorded consents, in <c>.kodemancer/state/project.autonomy.json</c> (git-ignored like all state; a dotted name
/// can never be a spec's state file, M3-08 F-01). Writes are atomic and compare-before-write; an unreadable file is a coded
/// error, never read as consent (fail closed).
/// </summary>
public static class AutonomyConsents
{
    public const string FileName = "project.autonomy.json";

    /// <param name="GuidedFeatures">M3-15: features switched back to Guided on their lane while a project consent covers them;
    /// absent in older files (none).</param>
    private sealed record ConsentFile(int Version, IReadOnlyList<AutonomyConsent> Consents,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? GuidedFeatures = null);

    public static string FilePath(DeliveryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Path.Combine(paths.StateDir, FileName);
    }

    /// <summary>
    /// The user accepted the dialog: records the consent under the repository's Git identity (as plan approval records who,
    /// M2-05), replacing an earlier one of the same scope. The limit is optional; one that is set must be positive.
    /// </summary>
    public static Result<AutonomyConsent, DeliveryError> Accept(string repoRoot, ConsentScope scope, string? specId, decimal? spendLimitUsd, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        var opened = GitRepository.Open(repoRoot);
        if (!opened.TryGetValue(out var main))
            return new DeliveryError(opened.Error.Code, opened.Error.Detail);
        using (main)
        {
            var who = GitIdentity.Resolve(main).TryGetValue(out var id) ? id : GitIdentity.From(null, null);
            return Record(new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath), new AutonomyConsent(scope, specId, who.Name, now, spendLimitUsd));
        }
    }

    public static Result<AutonomyConsent, DeliveryError> Record(DeliveryPaths paths, AutonomyConsent consent)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(consent);
        if (consent.SpendLimitUsd is <= 0)
            return new DeliveryError(AutonomyCodes.LimitInvalid, $"the spending limit must be above zero, not {consent.SpendLimitUsd}");
        if ((consent.Scope == ConsentScope.Feature) != (consent.SpecId is not null) || (consent.SpecId is { } id && !DeliveryIds.IsValid(id)))
            return new DeliveryError(DeliveryCodes.InvalidId, "a feature consent names one valid spec id; a project consent names none");
        var read = Read(paths);
        if (!read.TryGetValue(out var current))
            return read.Error;
        var kept = current.Consents.Where(c => !Same(c, consent.Scope, consent.SpecId)).Append(consent).ToList();
        // M3-15: a feature's own yes replaces its lane's earlier Guided choice.
        var guided = consent.SpecId is { } spec ? current.Guided.Where(g => !SameId(g, spec)).ToList() : current.Guided;
        return Write(paths, kept, guided, current.Hash) is { } error ? error : consent;
    }

    /// <summary>Removes the consent of that scope (the user switched back to Guided); nothing recorded is not an error.</summary>
    public static DeliveryError? Withdraw(DeliveryPaths paths, ConsentScope scope, string? specId)
    {
        var read = Read(paths);
        if (!read.TryGetValue(out var current))
            return read.Error;
        var kept = current.Consents.Where(c => !Same(c, scope, specId)).ToList();
        return kept.Count == current.Consents.Count ? null : Write(paths, kept, current.Guided, current.Hash);
    }

    /// <summary>
    /// M3-15: the lane's switch moved to Guided. The feature's own consent is removed, and while a project consent covers the
    /// project the feature is marked Guided, so <see cref="For"/> no longer returns the project's yes for it (a run under it
    /// stops at its next safe point, review F-03). Without a project consent only the feature's own is removed.
    /// </summary>
    public static DeliveryError? ChooseGuided(DeliveryPaths paths, string specId)
    {
        ArgumentException.ThrowIfNullOrEmpty(specId);
        var read = Read(paths);
        if (!read.TryGetValue(out var current))
            return read.Error;
        var kept = current.Consents.Where(c => !Same(c, ConsentScope.Feature, specId)).ToList();
        var project = kept.Any(c => c.Scope == ConsentScope.Project);
        var guided = project && !current.Guided.Any(g => SameId(g, specId)) ? [.. current.Guided, specId] : current.Guided;
        return kept.Count == current.Consents.Count && guided.Count == current.Guided.Count ? null : Write(paths, kept, guided, current.Hash);
    }

    /// <summary>
    /// The consent that covers <paramref name="specId"/>: its own, else the project's unless its lane was switched to Guided
    /// (M3-15); null when none (an error when unreadable).
    /// </summary>
    public static Result<AutonomyConsent?, DeliveryError> For(DeliveryPaths paths, string specId)
    {
        var read = Read(paths);
        if (!read.TryGetValue(out var current))
            return read.Error;
        return Result.Ok<AutonomyConsent?, DeliveryError>(current.Consents.FirstOrDefault(c => Same(c, ConsentScope.Feature, specId))
            ?? (current.Guided.Any(g => SameId(g, specId)) ? null : current.Consents.FirstOrDefault(c => c.Scope == ConsentScope.Project)));
    }

    /// <summary>M3-15: the project's own consent (Settings › How features run); null when none or unreadable (fail closed).</summary>
    public static AutonomyConsent? ForProject(DeliveryPaths paths) =>
        Read(paths) is { IsSuccess: true } read ? read.Value.Consents.FirstOrDefault(c => c.Scope == ConsentScope.Project) : null;

    /// <summary>The covering consent (<see cref="For"/>); none or an unreadable file is null (fail closed).</summary>
    public static AutonomyConsent? Covering(DeliveryPaths paths, string specId) =>
        For(paths, specId) is { IsSuccess: true, Value: { } consent } ? consent : null;

    /// <summary>
    /// M3-24: the app's run follows its switch. A run left Guided (or unset) for a spec with a covering consent runs
    /// Autonomous, capped by <see cref="EffectiveCap"/>. M3-15 (review F-04 closed): the covering consent is the feature's own
    /// or the project's (Settings), unless the lane chose Guided; the lane's switch reads the same one. Supervised
    /// and an explicit choice of Autonomous are kept as given (<see cref="DeliveryService.Allowed(DeliveryPaths, DeliverySettings)"/>
    /// still checks the latter). No consent, or a file that cannot be read, leaves the run Guided (fail closed). Read at every
    /// run start: turning Autonomous on during a Guided run applies from the next run.
    /// </summary>
    public static DeliverySettings FollowConsent(DeliveryPaths paths, DeliverySettings settings)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Autonomy is not (null or AutonomyMode.Guided) || Covering(paths, settings.SpecId) is not { } consent)
            return settings;
        return settings with { Autonomy = AutonomyMode.Autonomous, MaxUsd = EffectiveCap(settings.MaxUsd, consent) };
    }

    /// <summary>The feature's own consent; a project consent, none or an unreadable file is null (fail closed).</summary>
    public static AutonomyConsent? ForFeature(DeliveryPaths paths, string specId) =>
        For(paths, specId) is { IsSuccess: true, Value: { Scope: ConsentScope.Feature } consent } ? consent : null;

    /// <summary>
    /// Review F-02, the one rule for the limit a run uses (the run and the board's lane alike): the smaller of the run's cap
    /// and the consent's limit; either alone when the other is missing; none when neither is set.
    /// </summary>
    public static decimal? EffectiveCap(decimal? runCap, AutonomyConsent? consent) => (runCap, consent?.SpendLimitUsd) switch
    {
        ({ } run, { } limit) => Math.Min(run, limit),
        var (run, limit) => run ?? limit,
    };

    /// <summary>
    /// Review F-03: whether <paramref name="consent"/> (the one an Autonomous run started under) is still recorded; false once
    /// it is withdrawn or the file cannot be read (fail closed). Review F-05: the whole record must match (scope, spec, who,
    /// when, limit), so a consent accepted again, with another limit or none, also stops the run; the next run uses the new one.
    /// </summary>
    public static bool Holds(DeliveryPaths paths, AutonomyConsent consent)
    {
        ArgumentNullException.ThrowIfNull(consent);
        return Read(paths).TryGetValue(out var current) && current.Consents.Contains(consent);
    }

    private sealed record Current(IReadOnlyList<AutonomyConsent> Consents, IReadOnlyList<string> Guided, string? Hash);

    private static Result<Current, DeliveryError> Read(DeliveryPaths paths)
    {
        var read = AtomicFile.Read(FilePath(paths));
        if (!read.TryGetValue(out var file))
            return read.Error;
        if (!file.Exists)
            return new Current([], [], null);
        try
        {
            if (JsonSerializer.Deserialize<ConsentFile>(file.Bytes, Json) is { Consents: { } list } parsed && list.All(c => c is not null)
                && (parsed.GuidedFeatures ?? []).All(DeliveryIds.IsValid))
                return new Current(list, parsed.GuidedFeatures ?? [], file.Hash);
        }
        catch (JsonException)
        {
            // falls through to the coded result below
        }
        return new DeliveryError(DeliveryCodes.InvalidState, $"{FilePath(paths)} is not a consent file; Autonomous stays off until it is recorded again");
    }

    private static DeliveryError? Write(DeliveryPaths paths, IReadOnlyList<AutonomyConsent> consents, IReadOnlyList<string> guided, string? expectedHash)
    {
        try
        {
            Directory.CreateDirectory(paths.StateDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
        var file = new ConsentFile(1, consents, guided.Count == 0 ? null : guided);
        var written = AtomicFile.Write(FilePath(paths), JsonSerializer.SerializeToUtf8Bytes(file, Json), expectedHash);
        return written.IsSuccess ? null : written.Error;
    }

    private static bool Same(AutonomyConsent c, ConsentScope scope, string? specId) =>
        c.Scope == scope && string.Equals(c.SpecId, specId, GitNames.PathComparison);

    private static bool SameId(string a, string b) => string.Equals(a, b, GitNames.PathComparison);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };
}
