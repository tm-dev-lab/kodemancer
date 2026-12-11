using System.Text.Json;
using System.Text.Json.Serialization;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Hosting;

/// <summary>
/// M3-15: the project's Settings values beside its command list: the spending limits per task and per feature and Supervised
/// mode. Owner, 2026-12-10: no spending limit by default anywhere, so both limits are null (no limit) until the person sets
/// one; a set limit is above zero, never 0 for "none".
/// </summary>
public sealed record ProjectSettings(decimal? TaskLimitUsd, decimal? FeatureLimitUsd, bool Supervised)
{
    public static ProjectSettings Default { get; } = new(null, null, false);
}

/// <summary>A loaded settings file: the values and the hash a save compares against (null when there is no file yet).</summary>
public sealed record LoadedProjectSettings(ProjectSettings Settings, string? Hash);

/// <summary>
/// M3-15: <c>&lt;config dir&gt;/projects/&lt;sha256(repo)[16]&gt;.settings.json</c>, next to the project's
/// <c>.commands.json</c> (<see cref="ProjectPolicy"/>): with the user's config, never in the repository, so no agent
/// command can raise a limit. Atomic, compare-before-write; a damaged file is a coded error (<see cref="Unreadable"/>), never
/// read as "no limit". Every run of the project, the CLI's included, applies it through <see cref="Apply"/>.
/// </summary>
public static class ProjectSettingsStore
{
    /// <summary>The file cannot be read or is not a settings file (gap2/StatesA "This project's settings file is damaged").</summary>
    public const string Unreadable = "settings_unreadable";

    /// <summary>The file changed between load and save (another window or the CLI); nothing was written.</summary>
    public const string Changed = "settings_changed";

    public const string WriteFailed = "settings_write_failed";

    /// <summary>The config folder is unknown (no APPDATA, XDG or HOME): nothing can be saved.</summary>
    public const string NoFolder = "settings_no_folder";

    public const string LimitInvalid = AutonomyCodes.LimitInvalid;

    private sealed record FileShape(decimal? TaskLimitUsd, decimal? FeatureLimitUsd, bool Supervised);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string? FileFor(HostContext host, string repo) =>
        ProjectPolicy.FileFor(host, repo) is { } commands ? commands[..^".commands.json".Length] + ".settings.json" : null;

    /// <summary>The project's settings; no file (or no config folder) is <see cref="ProjectSettings.Default"/>.</summary>
    public static Result<LoadedProjectSettings, BindingError> Load(HostContext host, string repo)
    {
        if (FileFor(host, repo) is not { } file)
            return new LoadedProjectSettings(ProjectSettings.Default, null);
        var read = AtomicFile.Read(file);
        if (!read.TryGetValue(out var snapshot))
            return new BindingError(Unreadable, file);
        if (!snapshot.Exists)
            return new LoadedProjectSettings(ProjectSettings.Default, null);
        try
        {
            if (JsonSerializer.Deserialize<FileShape>(snapshot.Bytes, Json) is { } shape && Valid(shape.TaskLimitUsd) && Valid(shape.FeatureLimitUsd))
                return new LoadedProjectSettings(new ProjectSettings(shape.TaskLimitUsd, shape.FeatureLimitUsd, shape.Supervised), snapshot.Hash);
        }
        catch (JsonException)
        {
            // falls through to the coded error
        }
        return new BindingError(Unreadable, file);
    }

    /// <summary>Writes <paramref name="settings"/> when the file still has <paramref name="expectedHash"/>; the new hash.</summary>
    public static Result<string, BindingError> Save(HostContext host, string repo, ProjectSettings settings, string? expectedHash)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Valid(settings.TaskLimitUsd) || !Valid(settings.FeatureLimitUsd))
            return new BindingError(LimitInvalid);
        if (FileFor(host, repo) is not { } file)
            return new BindingError(NoFolder);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new BindingError(WriteFailed, file);
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new FileShape(settings.TaskLimitUsd, settings.FeatureLimitUsd, settings.Supervised), Json);
        var written = AtomicFile.Write(file, bytes, expectedHash);
        return written.TryGetValue(out var hash) ? hash
            : new BindingError(written.Error.Code == DeliveryCodes.ExternalEdit ? Changed : WriteFailed, file);
    }

    /// <summary>
    /// The settings a run uses: the smaller of the run's own cap and the project's limit, per feature and per task (either alone
    /// when the other is missing; none when neither is set), and Supervised for a run that named no mode. A damaged file stops
    /// the run (a limit the person set is never ignored).
    /// </summary>
    public static Result<DeliverySettings, HostingError> Apply(HostContext host, string repo, DeliverySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var loaded = Load(host, repo);
        if (!loaded.TryGetValue(out var file))
            return new HostingError(Unreadable, $"the project's settings file {loaded.Error.Subject} cannot be read; fix or remove it in Settings");
        var s = file.Settings;
        return settings with
        {
            MaxUsd = Min(settings.MaxUsd, s.FeatureLimitUsd),
            TaskMaxUsd = Min(settings.TaskMaxUsd, s.TaskLimitUsd),
            Autonomy = settings.Autonomy ?? (s.Supervised ? AutonomyMode.Supervised : null),
        };
    }

    public static decimal? Min(decimal? a, decimal? b) => a is { } x && b is { } y ? Math.Min(x, y) : a ?? b;

    private static bool Valid(decimal? limit) => limit is null or > 0;
}
