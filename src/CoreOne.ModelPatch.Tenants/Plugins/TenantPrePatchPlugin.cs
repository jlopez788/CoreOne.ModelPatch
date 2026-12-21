using CoreOne.Identity.Attributes;
using CoreOne.Identity.Contracts;
using CoreOne.ModelPatch.Abstract;
using CoreOne.ModelPatch.Abstract.Models;
using CoreOne.ModelPatch.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Reflection;

namespace CoreOne.ModelPatch.Tenants.Plugins;

/// <summary>
/// Plugin that validates and enforces tenant isolation before patching.
/// Ensures that incoming deltas and updates to existing entities belong to the current tenant.
/// </summary>
public class TenantPrePatchPlugin : IPrePatchPlugin
{
    private readonly ILogger<TenantPrePatchPlugin> _logger;
    private readonly ModelOptions _modelOptions;
    private readonly TenantPluginOptions _options;
    private readonly ITenantProvider _tenantProvider;

    public TenantPrePatchPlugin(
        ITenantProvider tenantProvider,
        TenantPluginOptions options,
        ILogger<TenantPrePatchPlugin> logger)
        : this(tenantProvider, options, Options.Create(new ModelOptions()), logger)
    { }

    public TenantPrePatchPlugin(
        ITenantProvider tenantProvider,
        TenantPluginOptions options,
        IOptions<ModelOptions> modelOptions,
        ILogger<TenantPrePatchPlugin> logger)
    {
        _tenantProvider = tenantProvider ?? throw new ArgumentNullException(nameof(tenantProvider));
        _options = options ?? new TenantPluginOptions();
        _modelOptions = modelOptions?.Value ?? new ModelOptions();
        _logger = logger;
    }

    public int Order => 9999; // Run early in the pre-patch pipeline, before patch is applied

    public async ValueTask<IResult> Execute(ModelProcessContext context, CancellationToken cancellationToken = default)
    {
        var isMultiTenant = context.Type.GetCustomAttribute<TenantOwnedAttribute>() is not null
            || _options.MultiTenantEntityTypes.Contains(context.Type);
        if (!isMultiTenant)
            return Result.Ok;

        var tenantInfo = context.Context.Properties
              .Select(p => new {
                  tenantKey = p.Value.GetCustomAttribute<TenantKeyAttribute>(),
                  metadata = p.Value
              }).FirstOrDefault(p => p.tenantKey is not null);

        if (tenantInfo is null || tenantInfo.metadata == Metadata.Empty)
            return Result.Ok;

        // Get current tenant ID
        var tenantKey = await _tenantProvider.GetTenantKey().ConfigureAwait(false);
        if (tenantKey is null)
        {
            _logger.LogWarning("Unable to resolve tenant ID for validation of entity type {EntityType}", context.Type.Name);
            return Result.Fail("Tenant key is required");
        }

        var match = _modelOptions.ResolveDeltaField(new DeltaFieldLookup(context.Delta, tenantInfo.metadata));
        if (match.Found)
        {
            if (!TenantKeysMatch(match.Value, tenantKey))
            {
                var message = $"Tenant key mismatch for {context.Type.Name}.";
                _logger.LogWarning(message);
                if (_options.FailOnTenantMismatch)
                    return Result.Fail(message);
            }
        }
        else
        {
            var preferredName = _modelOptions.GetPreferredName(tenantInfo.metadata);
            context.Delta[preferredName] = tenantKey;
        }

        if (context.State == CrudType.Updated)
        {
            var currentTenant = tenantInfo.metadata.GetValue(context.Model);
            if (!TenantKeysMatch(currentTenant, tenantKey))
            {
                var message = $"Entity of type {context.Type.Name} does not belong to tenant {currentTenant}. Found tenant {tenantKey}.";
                _logger.LogWarning(message);
                return _options.FailOnTenantMismatch ? Result.Fail(message) : Result.Ok;
            }
        }

        return Result.Ok;
    }

    private static bool TenantKeysMatch(object? left, object? right)
    {
        return left is null || right is null
            ? left is null && right is null
            : Equals(left, right) || string.Equals(left.ToString(), right.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}