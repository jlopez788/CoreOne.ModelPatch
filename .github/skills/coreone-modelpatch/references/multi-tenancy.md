# Multi-Tenancy (`CoreOne.ModelPatch.Tenants`)

Optional package that automatically enforces tenant isolation on EF Core patch operations via `TenantPrePatchPlugin` (`Order = 9999`, executing first in the pre-patch pipeline).

## Setup

### 1. Mark Entities with `CoreOne.Identity.Attributes`

```csharp
using CoreOne.Identity.Attributes;

[TenantOwned]
public class Invoice
{
    public Guid Id { get; set; }

    [TenantKey]
    public string TenantId { get; set; } = "";

    public decimal Amount { get; set; }
}
```

*(You can also enroll entity types without `[TenantOwned]` via `options.MultiTenantEntityTypes.Add(typeof(Invoice))`; the entity still needs a `[TenantKey]` property.)*

### 2. Register Services

```csharp
using CoreOne.ModelPatch.Extensions;
using CoreOne.ModelPatch.Tenants;
using CoreOne.ModelPatch.Tenants.Services;

services.AddModelPatch();
services.AddTenantSupport(options => {
    options.TenantAccessor = new UserClaimTenantAccessor("tenant_id");
    options.FailOnTenantMismatch = true; // Default: true
});
```

`AddTenantSupport(...)` registers:
- `IOptions<TenantPluginOptions>` + singleton `TenantPluginOptions`
- Scoped `ITenantProvider` → `HttpContextTenantProvider` (plus `IHttpContextAccessor`)
- Scoped `IPrePatchPlugin` → `TenantPrePatchPlugin`

## Built-in HTTP Tenant Accessors

| Accessor | Source | Example |
|---|---|---|
| `UserClaimTenantAccessor(claimType)` | `HttpContext.User` claim | `new UserClaimTenantAccessor("tenant_id")` |
| `HeaderTenantAccessor(headerName)` | `HttpContext.Request.Headers` | `new HeaderTenantAccessor("X-Tenant-Id")` |
| `RouteParameterTenantAccessor(parameterName)` | `HttpContext.Request.RouteValues` (fallback `GetRouteData().Values`) | `new RouteParameterTenantAccessor("tenantId")` |

Custom HTTP accessors can inherit from `HttpContextTenantAccessor` and override `OnGetTenantKey(HttpContext context)`.

## Custom `ITenantProvider`

For non-HTTP or custom tenant resolution (e.g., background jobs, session, ambient context):

```csharp
using CoreOne.Identity.Contracts;

public sealed class AmbientTenantProvider : ITenantProvider
{
    public ValueTask<object?> GetTenantKey() => ValueTask.FromResult<object?>(CurrentTenant.Id);
}

services.AddTenantSupport<AmbientTenantProvider>(options => {
    options.FailOnTenantMismatch = true;
});
```

## Runtime Validation Behavior

For every entity marked `[TenantOwned]` (or listed in `MultiTenantEntityTypes`) with a `[TenantKey]` property:
1. Resolves current tenant via `ITenantProvider.GetTenantKey()`. If `null`, fails with `"Tenant key is required"`.
2. Checks the delta using `ModelOptions.ResolveDeltaField` (honoring `NameResolver` / JSON attributes):
   - **Present in delta:** verifies it matches the current tenant (equality or case-insensitive `ToString()`). Mismatch fails when `FailOnTenantMismatch = true` (logs warning when `false`).
   - **Absent from delta:** automatically injects the current tenant key into the delta using the preferred property name.
3. **On `CrudType.Updated`:** verifies the existing entity's `[TenantKey]` value matches the current tenant to block cross-tenant overwrites.

## Obsolete API Replacements

Do not use these legacy names in new code:
- `TenatAccessor` → use `TenantAccessor`
- `ThrowOnTenantMismatch` → use `FailOnTenantMismatch`
- `HttpContexTenatAccessor` → use `HttpContextTenantAccessor`
- `AuthorizationHeaderTenantAccessor` → use `HeaderTenantAccessor`
