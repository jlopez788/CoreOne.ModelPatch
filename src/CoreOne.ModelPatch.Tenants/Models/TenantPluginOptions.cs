using CoreOne.ModelPatch.Tenants.Services;

namespace CoreOne.ModelPatch.Tenants;

/// <summary>
/// Configuration options for the tenant plugin system.
/// </summary>
public class TenantPluginOptions
{
    /// <summary>
    /// Entity types that support multi-tenancy in addition to entities decorated with <c>[TenantOwned]</c>.
    /// </summary>
    public HashSet<Type> MultiTenantEntityTypes { get; init; } = [];

    /// <summary>
    /// Tenant accessor to extract tenant ID from HttpContext
    /// </summary>
    public HttpContextTenantAccessor? TenantAccessor { get; set; }

    /// <summary>
    /// Obsolete alias for <see cref="TenantAccessor"/>.
    /// </summary>
    [Obsolete("Use TenantAccessor instead.")]
    public HttpContextTenantAccessor? TenatAccessor
    {
        get => TenantAccessor;
        set => TenantAccessor = value;
    }

    /// <summary>
    /// Whether to fail the patch operation when the tenant ID doesn't match during validation.
    /// If false, logs a warning instead.
    /// </summary>
    public bool FailOnTenantMismatch { get; set; } = true;

    /// <summary>
    /// Obsolete alias for <see cref="FailOnTenantMismatch"/>.
    /// </summary>
    [Obsolete("Use FailOnTenantMismatch instead.")]
    public bool ThrowOnTenantMismatch
    {
        get => FailOnTenantMismatch;
        set => FailOnTenantMismatch = value;
    }
}