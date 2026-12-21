# Deltas & Patching

## Creating Deltas

`Delta` is a case-insensitive dictionary (`Data<string, object>` using `MStringComparer.OrdinalIgnoreCase`). `Delta<TModel>` ties a delta to a concrete entity type (`where TModel : class, new()`).

```csharp
using CoreOne.ModelPatch.Abstract;
using CoreOne.ModelPatch.Extensions;

// 1. Manual delta
var delta = new Delta<User> {
    ["Id"] = userId,
    ["Name"] = "Alice"
};

// 2. From an entity (null properties are omitted via NullValueHandling.Ignore)
var fromEntity = user.ToDelta();

// 3. From a DTO or anonymous object with an explicit allow-list
var fromDto = dto.ToDelta<User>(u => u.Id, u => u.Name, u => u.Email);
// or by field names:
var byNames = dto.ToDelta<User>("Id", "Name");

// 4. Customize before patching
var customized = user.ToDelta(d => d.Remove("InternalNotes"));

// 5. Batch collection
DeltaCollection<User> batch = users.ToDeltaCollection();
```

**Notes on `.ToDelta(...)`:**
- Serialization uses `Newtonsoft.Json` with `NullValueHandling.Ignore` and `ReferenceLoopHandling.Ignore`, so `null` properties on the source object are omitted unless explicitly set on the `Delta`.
- Expression allow-lists (`params Expression<Func<TEntity, object?>>[]`) automatically include the CLR property name plus any `[JsonProperty]` and `[JsonPropertyName]` attribute names on that member.

## Applying Patches

`IDataModelService<TContext>` supports single deltas, homogeneous batches, and mixed collections. `DataModelServiceExtensions` adds direct model/DTO overloads:

```csharp
// Single delta
PatchResult res = await service.Patch(delta, ct);

// Direct model or DTO with allow-list
PatchResult res2 = await service.Patch<AppDbContext, User, UpdateUserDto>(
    dto,
    [u => u.Id, u => u.Name],
    ct);

// Batch of same entity type (single transaction)
PatchResult batchRes = await service.Patch(deltaCollection, ct);

// Heterogeneous collection of entities (single transaction)
PatchResult mixedRes = await service.PatchCollection([user, tag, order], ct);
```

Passing a `null` DTO to the `Patch<TContext, TEntity, TDto>` overloads returns a failed `PatchResult` without opening a transaction.

## Entity Resolution & Upserts

`ModelContext` discovers key groups automatically:
1. **Primary key group:** properties with `[Key]`; if none, properties named `Id`, `Key`, `{TypeName}Id`, or `{TypeName}Key`.
2. **Unique index groups:** every `[Index(..., IsUnique = true)]` attribute on the entity class.

Lookup behavior:
- Key groups are combined with **OR** (inner composite keys with **AND**).
- Both `DbSet<T>.Local` (already tracked in the same batch) and the database are queried.
- If a match is found by primary key **or** unique index, the entity is **updated** (`CrudType.Updated`); otherwise a new entity is **created** (`CrudType.Created`).
- Default/empty values (`Guid.Empty`, default value types for single primary keys, default `ICoreId<,>`) are excluded from lookup predicates so they trigger creation instead of matching default rows.
- Only primitive/value types, enums, nullable variants, and `ICoreId<,>` properties are patched directly; primary keys and concurrency tokens are excluded from normal property copying.

## Parent-Child Graph Processing

When a delta contains a JSON array (`JArray` of `JObject`s) matching an entity collection navigation property (`ICollection<TChild>`):
1. The parent entity is patched first and its primary keys are captured.
2. Child foreign key discovery checks `[InverseProperty]` → `[ForeignKey]` on the child, falling back to `{ParentTypeName}Id` or `{ParentTypeName}Key`.
3. Parent key values are injected into each child entity automatically, and each child is recursively processed through the full plugin + patch pipeline within the same transaction.

## Inspecting `PatchResult`

```csharp
if (result.Success) // ResultType == ResultType.Success
{
    int rows = result.Rows;
    int created = result.Created;
    int updated = result.Updated;
    int unchanged = result.Unchanged; // alias for result.Read

    var users = result.Get<User>();
    var createdUsers = result.Get<User>(s => s.CrudType == CrudType.Created);
}
else
{
    string? error = result.Message;
}
```

## Transactions (`TransactionState`)

Every `DataModelService<TContext>.Patch*` call runs inside `Context.Database.CreateExecutionStrategy()` and `Context.BeginTransaction(ct)`. `TransactionState` implements `IAsyncDisposable` and automatically rolls back on disposal if `Commit()` was not called.
