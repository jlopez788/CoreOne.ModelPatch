# Plugins & Validation

## Execution Pipeline & Ordering

`PatchPluginProvider` executes registered plugins in **descending `Order`** (higher values run first) and short-circuits on the first failing `IResult` or exception (returning `Result.FromException(ex)` and rolling back the transaction).

### Built-in Pipeline Order

| Phase | Plugin | `Order` | Behavior |
|---|---|---|---|
| Pre-patch | `TenantPrePatchPlugin` *(Tenants pkg)* | `9999` | Validates/injects `[TenantKey]` on `[TenantOwned]` / configured entities |
| Pre-patch | `StrictPropertyValidationPlugin` | `1001` | When `StrictPropertyMatching = true`, fails on delta keys not matching any entity property or preferred name |
| Pre-patch | `ConcurrencyTokenValidationPlugin` | `800` | On `CrudType.Updated`, validates `[Timestamp]` / `[ConcurrencyCheck]` tokens (supports `byte[]`, Base64 strings, and parsed value types) |
| Pre-patch | `ModelAttributeValidationPlugin` | `100` | On `CrudType.Updated`, enforces `[PatchRestrict]` attributes on entity properties |
| *Patch* | `DataModelService.PatchModel` | — | Applies delta values, resolves parent links, generates missing primary keys |
| Post-patch | `ModelStateValidationPlugin` | `1000` | Runs `context.Model.ValidateModel(services, true)` before persistence |

## Writing Custom Plugins

Implement `IPrePatchPlugin` (before delta is applied) or `IPostPatchPlugin` (after delta is applied, before `SaveChangesAsync`):

```csharp
using CoreOne.ModelPatch.Abstract;
using CoreOne.ModelPatch.Abstract.Models;
using CoreOne.Results;

public sealed class AuditTimestampPlugin : IPrePatchPlugin
{
    public int Order => 500;

    public ValueTask<IResult> Execute(ModelProcessContext context, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        if (context.State == CrudType.Created)
            context.Delta["CreatedAt"] = now;
        context.Delta["UpdatedAt"] = now;
        return ValueTask.FromResult(Result.Ok);
    }
}

// Register with TryAddEnumerable so built-in plugins are preserved
services.TryAddEnumerable(ServiceDescriptor.Scoped<IPrePatchPlugin, AuditTimestampPlugin>());
```

`ModelProcessContext` exposes:
- `Context` (`ModelContext`): discovered properties, keys, concurrency tokens, parent link
- `Delta`: mutable delta dictionary for the current entity
- `Model`: existing tracked entity (on `Updated`) or new instance (on `Created`)
- `State`: `CrudType.Created` or `CrudType.Updated`
- `Type`: `Context.Type`
- `AdditionalProperties`: case-insensitive `Data<string, object>` bag for passing data between pre- and post-patch plugins

## Disabling Specific Plugins

Exclude built-in or custom plugins per `ModelOptions` via `ExcludePlugins` (matches exact type or assignable base/interface type):

```csharp
services.AddModelPatch(options => {
    options.ExcludePlugins.Add(typeof(ModelStateValidationPlugin));
});
```

## `[PatchRestrict]` Attribute

Controls whether properties can be modified on **update** operations (`CrudType.Updated` only; creates are unaffected):

```csharp
using CoreOne.ModelPatch.Abstract.Attributes;
using CoreOne.ModelPatch.Abstract.Models;

public class User
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";

    [PatchRestrict(PatchRestrictionType.DenyUpdateSilently)]
    public DateTime CreatedAt { get; set; } // Removed from delta; patch continues

    [PatchRestrict(PatchRestrictionType.DenyUpdateBadRequest)]
    public string Role { get; set; } = "";  // Fails the patch if present in delta
}
```

## Optimistic Concurrency Tokens

`ModelContext` automatically discovers properties marked with `[Timestamp]` or `[ConcurrencyCheck]`:
- Concurrency token properties are automatically ignored during property assignment so incoming delta tokens never overwrite the tracked value.
- On `CrudType.Updated`, `ConcurrencyTokenValidationPlugin` compares provided tokens against `context.Model`:
  - `byte[]` tokens accept `byte[]`, `IEnumerable<byte>`, or Base64 `string`.
  - If `RequireConcurrencyTokenForUpdates = true` and no token is supplied in the update delta, the patch fails.
  - If `ValidateConcurrencyTokens = true` (default) and a provided token does not match, the patch fails.
