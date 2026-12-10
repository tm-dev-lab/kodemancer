using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Hosting;

/// <summary>Binds a tier to a backend: key check with typed errors first, then the core <see cref="TierResolver"/>.</summary>
public sealed class ModelBinder
{
    private readonly ModelConfig _config;
    private readonly KeyResolver _keys;
    private readonly TierResolver _resolver;

    public ModelBinder(ModelConfig config, ModelCatalog catalog, HostContext host, Action<TransportNotice>? onNotice)
    {
        ArgumentNullException.ThrowIfNull(host);
        _config = config;
        _keys = new KeyResolver(host);
        _resolver = new TierResolver(config, catalog, r => _keys.Resolve(r, r).TryGetValue(out var k) ? k : null, Backends.Services(onNotice));
    }

    public TierResolver Resolver => _resolver;

    /// <summary>The key state of a connection: null when it needs none or it resolves, else the typed error.</summary>
    public BindingError? KeyProblem(ConnectionConfig connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.KeyRef is not { } keyRef)
        {
            return null;
        }
        var key = _keys.Resolve(keyRef, connection.Id);
        return key.IsSuccess ? null : key.Error;
    }

    public Result<ResolvedModel, BindingError> Resolve(Tier tier)
    {
        if (_config.Tiers.TryGetValue(tier, out var binding) && _config.Connection(binding.Connection) is { } connection && KeyProblem(connection) is { } problem)
        {
            return problem;
        }
        return _resolver.Resolve(tier);
    }

    /// <summary>The loop options for a resolved model and an optional USD cap (typed <c>pricing_unknown</c>).</summary>
    public static Result<AgentLoopOptions, BindingError> Options(ResolvedModel model, AgentLoopOptions baseOptions, decimal? maxUsd)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(baseOptions);
        var options = maxUsd is { } usd ? baseOptions with { Budget = new RunBudget(MaxUsd: usd) } : baseOptions;
        return model.Apply(options);
    }
}
