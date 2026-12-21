# Configuration & Key Generation

## DI Registration

Register all core services with `AddModelPatch`:

```csharp
using CoreOne.ModelPatch.Extensions;

services.AddModelPatch(options => {
    options.UseJsonPropertyNames();               // Newtonsoft + System.Text.Json attributes
    options.StrictPropertyMatching = true;        // Fail on unknown delta keys
    options.ValidateConcurrencyTokens = true;     // Default: true
    options.RequireConcurrencyTokenForUpdates = false;
    options.IgnoreFields.Add(typeof(User), nameof(User.PasswordHash));
});
```

What `AddModelPatch` registers:
- `IOptions<ModelOptions>` and singleton `ModelOptions` (via `IOptions<ModelOptions>.Value`)
- Scoped `IDataModelService<>` → `DataModelService<>`
- Scoped `IKeyGenerator<Guid>` → `GuidGenerator` (version 7 GUIDs)
- Scoped open-generic `IKeyGenerator<>` → `StronglyTypedIdGenerator<>`
- Scoped `PatchPluginProvider`
- Built-in plugins via `TryAddEnumerable`: `StrictPropertyValidationPlugin`, `ConcurrencyTokenValidationPlugin`, `ModelAttributeValidationPlugin`, `ModelStateValidationPlugin`

## `ModelOptions` Reference

| Property | Default | Purpose |
|---|---|---|
| `NameResolver` | `null` | Maps `Metadata` → preferred delta key name. Lookup checks preferred name first, then falls back to CLR property name. |
| `IgnoreFields` | empty (`OrdinalIgnoreCase`) | Per-entity property names skipped during patching (`options.IgnoreFields.Add(typeof(User), "Secret")`). |
| `Comparer` | `String` (`OrdinalIgnoreCase`), `Object` (`EqualityComparer<object>.Default`) | Type-specific equality comparers used to avoid redundant property writes. |
| `KeyGenerators` | empty | Per-key-type `IKeyGenerator` registry checked before DI `IKeyGenerator<TKey>`. |
| `StrictPropertyMatching` | `false` | When `true`, `StrictPropertyValidationPlugin` fails if delta contains unknown keys. |
| `ValidateConcurrencyTokens` | `true` | Validates provided `[Timestamp]` / `[ConcurrencyCheck]` values on updates. |
| `RequireConcurrencyTokenForUpdates` | `false` | Requires at least one concurrency token in update deltas when entity defines tokens. |
| `ExcludePlugins` | empty | Plugin types (or base types/interfaces) to omit from `PatchPluginProvider`. |

## JSON Property Name Resolution

Use the fluent helpers in `ModelOptionsJsonExtensions` (they compose with any previously configured `NameResolver`):

```csharp
options.UseNewtonsoftJsonPropertyNames();  // [JsonProperty("...")]
options.UseSystemTextJsonPropertyNames();  // [JsonPropertyName("...")]
options.UseJsonPropertyNames();            // [JsonProperty] ?? [JsonPropertyName] ?? fallback
```

Delta field resolution (`options.ResolveDeltaField(new DeltaFieldLookup(delta, metadata))`) always checks the resolved preferred name first and falls back to the CLR property name if different.

## Primary Key Generation

Resolution order when creating an entity (or when a key is empty):
1. `ModelOptions.KeyGenerators` (checked for exact key type, then nullable underlying type).
2. DI `IKeyGenerator<TKey>` for the underlying key type.

Built-in generators:
- **`GuidGenerator`**: `IKeyGenerator<Guid>` returning `Guid.CreateVersion7()`.
- **`StronglyTypedIdGenerator<T>`**: `IKeyGenerator<T>` where `T : ICoreId<T>` and `T` has a public single-argument `Guid` constructor.

For `Guid`, `Guid?`, and `ICoreId<,>` keys, auto-generation is required if no valid key is supplied in the delta (throws `InvalidOperationException` if no generator is registered). For other key types (e.g., `int`, `long`, `string`), auto-generation is optional — register a custom generator to enable it, or rely on database identity / incoming delta values.

```csharp
public sealed class CustomGuidGenerator : IKeyGenerator<Guid>
{
    public Guid Create() => Guid.CreateVersion7();
    public KeyModel CreateKey() => KeyModel.Create(Create());
}

// Per-options registration (takes precedence over DI)
services.AddModelPatch(options => {
    options.AddKeyGenerator(new CustomGuidGenerator());
});
```
