---
name: coreone-modelpatch
description: Guide for CoreOne.ModelPatch (Abstract, Core, Tenants) — delta-based partial entity updates (PATCH) for .NET & EF Core with nested graph resolution, unique-key upserts, concurrency validation, extensible plugins, key generators, and multi-tenancy. Load this skill instead of reading CoreOne.ModelPatch source files.
---

# CoreOne.ModelPatch Skill

> **Token-Saving Rule:** Read [`./references/api-signatures.md`](./references/api-signatures.md) for exact public C# signatures and the focused domain guides below for behavior, edge cases, and DI wiring. Do **not** grep or read `CoreOne.ModelPatch` source files unless modifying the library itself.

## Packages

| Package | Role |
|---|---|
| `CoreOne.ModelPatch.Abstract` | Contracts (`Delta<T>`, `IDataModelService<TContext>`, `IKeyGenerator<TKey>`, `IPrePatchPlugin`, `IPostPatchPlugin`, `ModelOptions`, `PatchResult`, `[PatchRestrict]`) |
| `CoreOne.ModelPatch` | Core EF Core implementation (`DataModelService<TContext>`, `AddModelPatch`, built-in plugins, key generators, `.ToDelta()`, JSON name resolvers) |
| `CoreOne.ModelPatch.Tenants` | Optional ASP.NET Core multi-tenancy plugin (`AddTenantSupport`, `TenantPrePatchPlugin`, `TenantPluginOptions`, HTTP tenant accessors) |

## Domain Reference Guides

| # | Area | Reference File | Key Types & Extensions | When to Load |
|---|---|---|---|---|
| 0 | Complete API Signatures | [`./references/api-signatures.md`](./references/api-signatures.md) | All public interfaces, classes, records, enums, attributes, and extension methods | Always check first for exact method signatures, overloads, and namespaces |
| 1 | Deltas & Patching | [`./references/deltas-and-patching.md`](./references/deltas-and-patching.md) | `Delta`, `Delta<T>`, `DeltaCollection<T>`, `DeltaExtensions.ToDelta`, `IDataModelService<TContext>`, `DataModelServiceExtensions`, `PatchResult`, `ModelState`, `CrudType`, `TransactionState` | Creating deltas from models/DTOs, applying single/batch/mixed patches, nested child collections, unique index upserts, inspecting results |
| 2 | Configuration & Key Generation | [`./references/configuration-and-keys.md`](./references/configuration-and-keys.md) | `AddModelPatch`, `ModelOptions`, `ModelOptionsJsonExtensions`, `ModelOptionExtensions`, `IKeyGenerator<TKey>`, `GuidGenerator`, `StronglyTypedIdGenerator<T>` | Configuring DI, JSON property name resolution, `IgnoreFields`, custom comparers, or primary key auto-generation |
| 3 | Plugins & Validation | [`./references/plugins-and-validation.md`](./references/plugins-and-validation.md) | `IPrePatchPlugin`, `IPostPatchPlugin`, `ModelProcessContext`, `PatchPluginProvider`, `StrictPropertyValidationPlugin`, `ConcurrencyTokenValidationPlugin`, `ModelAttributeValidationPlugin`, `ModelStateValidationPlugin`, `[PatchRestrict]` | Writing custom pre/post plugins, understanding execution order, disabling built-in plugins, concurrency checks, or property update restrictions |
| 4 | Multi-Tenancy | [`./references/multi-tenancy.md`](./references/multi-tenancy.md) | `AddTenantSupport`, `TenantPluginOptions`, `TenantPrePatchPlugin`, `HttpContextTenantProvider`, `UserClaimTenantAccessor`, `HeaderTenantAccessor`, `RouteParameterTenantAccessor` | Enforcing `[TenantOwned]` / `[TenantKey]` isolation, extracting tenant IDs from claims/headers/routes, or writing a custom `ITenantProvider` |

## Quick Decision Rules

1. **Inject `IDataModelService<TContext>`, not `DataModelService<TContext>`:** Register with `services.AddModelPatch(...)`. `DataModelService<TContext>` wraps every patch in `Context.Database.CreateExecutionStrategy()` and a `TransactionState` with automatic rollback on failure or exception.
2. **Use `Delta<T>` or DTO allow-lists for API endpoints:** Call `dto.ToDelta<TEntity>(e => e.Name, e => e.Email)` or `service.Patch<TContext, TEntity, TDto>(dto, includedProperties, ct)` to prevent over-posting; enable `ModelOptions.StrictPropertyMatching = true` to reject unknown fields.
3. **Keys & unique indexes drive upsert resolution:** Existing entities are looked up by primary key (`[Key]` or `Id`/`Key`/`{Type}Id`/`{Type}Key`) **OR** `[Index(..., IsUnique = true)]` groups. Missing `Guid`/`Guid?`/`ICoreId<,>` primary keys are auto-generated via DI (`GuidGenerator` / `StronglyTypedIdGenerator<T>`).
4. **Plugins execute in descending `Order` (higher runs first):** Built-in order: `TenantPrePatchPlugin` (9999) → `StrictPropertyValidationPlugin` (1001) → `ConcurrencyTokenValidationPlugin` (800) → `ModelAttributeValidationPlugin` (100) → patch applied → `ModelStateValidationPlugin` (1000). Use `ModelOptions.ExcludePlugins` to disable specific plugins.
5. **Prefer current tenant APIs:** Use `TenantAccessor`, `FailOnTenantMismatch`, `HttpContextTenantAccessor`, and `HeaderTenantAccessor` (the older `TenatAccessor`, `ThrowOnTenantMismatch`, `HttpContexTenatAccessor`, and `AuthorizationHeaderTenantAccessor` are `[Obsolete]`).
