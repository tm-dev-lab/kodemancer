using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Hosting;

namespace Kodemancer.Presentation.Settings;

/// <summary>
/// M3-15: the user's config file as Settings edits it (the CLI's, M3-02): loaded once, saved atomically with the hash it was read
/// with (<see cref="ConfigFile.Save"/>: another writer since then is <c>config_changed</c>, never overwritten; a config the loader
/// would refuse is never written). No file yet is an empty config at the default path, written on the first save.
/// Threads (review note 5): <see cref="Load"/> runs on the thread pool when the page opens, <see cref="Save"/> and the reads on
/// the UI thread. Load and Save take one lock, so a save never sees a half-loaded state (the config, its path and its hash
/// change together); <see cref="Config"/> is one reference, read as a whole.
/// </summary>
public sealed class ConfigSlot(SettingsServices services)
{
    private readonly SettingsServices _services = services ?? throw new ArgumentNullException(nameof(services));
    private readonly Lock _gate = new();
    private string? _hash;

    public static ModelConfig Empty { get; } = new(new EquatableList<ConnectionConfig>([]), new Dictionary<Tier, TierBinding>(), ReviewBinding.Default);

    public ModelConfig Config { get; private set; } = Empty;

    /// <summary>Where it is saved; null when no config folder is known.</summary>
    public string? Path { get; private set; }

    /// <summary>The file exists but cannot be read (it is then never written over).</summary>
    public BindingError? Problem { get; private set; }

    public bool CanSave => Path is not null && Problem is null;

    public void Load()
    {
        lock (_gate)
            LoadLocked();
    }

    private void LoadLocked()
    {
        var loaded = ConfigFile.Load(_services.Host, _services.ConfigPath, repo: null);
        if (loaded.TryGetValue(out var file))
        {
            (Config, Path, _hash, Problem) = (file.Config, file.Path, file.Hash, null);
            return;
        }
        _hash = null;
        Config = Empty;
        switch (loaded.Error.Code)
        {
            case "config_not_found":
                (Path, Problem) = (loaded.Error.Subject, null);
                break;
            case "config_location_unknown":
                (Path, Problem) = (null, null);
                break;
            default:
                (Path, Problem) = (_services.ConfigPath ?? HostPaths.DefaultConfigFile(_services.Host), loaded.Error);
                break;
        }
    }

    /// <summary>Writes <paramref name="next"/>; null when saved, else the coded reason (nothing written).</summary>
    public BindingError? Save(ModelConfig next)
    {
        ArgumentNullException.ThrowIfNull(next);
        lock (_gate)
            return SaveLocked(next);
    }

    private BindingError? SaveLocked(ModelConfig next)
    {
        if (Problem is not null)
            return Problem;
        if (Path is null)
            return new BindingError("config_location_unknown");
        var saved = ConfigFile.Save(Path, next, _hash);
        if (!saved.TryGetValue(out var hash))
            return saved.Error;
        (Config, _hash) = (next, hash);
        return null;
    }
}
