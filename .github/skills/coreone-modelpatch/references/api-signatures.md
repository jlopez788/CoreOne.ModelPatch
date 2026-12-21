# CoreOne.ModelPatch — Complete Public API Signatures

Exact public C# signatures across `CoreOne.ModelPatch.Abstract`, `CoreOne.ModelPatch`, and `CoreOne.ModelPatch.Tenants`.

---

## `CoreOne.ModelPatch` (in `CoreOne.ModelPatch.Abstract`)

```csharp
public interface IDataModelService<TContext> where TContext : DbContext
{
    TContext Context { get; }
    Task<PatchResult> Patch<T>(Delta<T> delta, CancellationToken cancellationToken = default) where T : class, new();
    Task<PatchResult> Patch<T>(DeltaCollection<T> items, CancellationToken cancellationToken = default) where T : class, new();
    Task<PatchResult> PatchCollection(IEnumerable<object?> items, CancellationToken cancellationToken = default);
}

public interface IReadOnlyCollectionResult<TModel> : IResult
{
    IReadOnlyCollection<TModel>? Items { get; }
}
```

---

## `CoreOne.ModelPatch.Abstract`

```csharp
public class Delta : Data<string, object>
{
    public Delta(); // case-insensitive (MStringComparer.OrdinalIgnoreCase)
}

public class Delta<TModel> : Delta where TModel : class, new() { }

public class DeltaCollection<TModel> : List<Delta<TModel>> where TModel : class, new() { }

public interface IKeyGenerator
{
    KeyModel CreateKey();
}

public interface IKeyGenerator<TKey> : IKeyGenerator where TKey : notnull
{
    TKey Create();
}

public interface IModelPatchPlugin
{
    int Order => 100; // higher values execute first
}

public interface IPrePatchPlugin : IModelPatchPlugin
{
    ValueTask<IResult> Execute(ModelProcessContext context, CancellationToken cancellationToken = default);
}

public interface IPostPatchPlugin : IModelPatchPlugin
{
    ValueTask<IResult> Execute(ModelProcessContext context, CancellationToken cancellationToken = default);
}
```

---

## `CoreOne.ModelPatch.Abstract.Attributes`

```csharp
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public class PatchRestrictAttribute(PatchRestrictionType scope = PatchRestrictionType.Default) : Attribute
{
    public PatchRestrictionType Scope { get; set; }
}
```

---

## `CoreOne.ModelPatch.Abstract.Models`

```csharp
[Flags]
public enum CrudType
{
    Created = 1,
    Read = 2,
    Updated = 4,
    Deleted = 8
}

public enum PatchRestrictionType
{
    Default,
    DenyUpdateSilently,
    DenyUpdateBadRequest
}

public class KeyModel(Type type, object model)
{
    public Type KeyType { get; }
    public object Model { get; }
    public static KeyModel Create<T>(T model) where T : notnull;
    public void Deconstruct(out Type keyType, out object model);
}

public record ModelKey(string Name, bool IsPrimaryKey);

public record ModelLink(List<ModelKey> ParentProperties, string ChildProperty);

public class ModelContext
{
    public IReadOnlyList<Metadata> ConcurrencyTokens { get; }
    public bool IsValid { get; }
    public List<List<ModelKey>> Keys { get; } // outer list = OR, inner list = AND
    public ModelLink? Link { get; }
    public Data<string, Metadata> Properties { get; }
    public Type Type { get; }
    public ModelContext(Type type, ModelLink? link = null);
    public static implicit operator ModelContext(Type type);
}

public class ModelOptions
{
    public Data<Type, IEqualityComparer> Comparer { get; } // defaults: String = OrdinalIgnoreCase, Object = EqualityComparer<object>.Default
    public DataHashSet<Type, string> IgnoreFields { get; }
    public Data<Type, IKeyGenerator> KeyGenerators { get; }
    public Func<Metadata, string>? NameResolver { get; set; }
    public bool StrictPropertyMatching { get; set; }
    public bool ValidateConcurrencyTokens { get; set; } = true;
    public bool RequireConcurrencyTokenForUpdates { get; set; }
    public HashSet<Type> ExcludePlugins { get; set; }
    public ModelOptions();
}

public class ModelProcessContext(ModelContext context, Delta delta, object model, CrudType state)
{
    public Data<string, object> AdditionalProperties { get; }
    public ModelContext Context { get; }
    public Delta Delta { get; }
    public object Model { get; }
    public CrudType State { get; }
    public Type Type { get; }
}

public class ModelState<T>(T model, CrudType crudType)
{
    public CrudType CrudType { get; init; }
    public T Model { get; init; }
    protected string ModelType { get; init; }
}

public class ModelState : ModelState<object>
{
    public ModelState(object model, CrudType crudType);
}

public class ProcessedModelCollection : IReadOnlyList<ModelState>
{
    public int Count { get; }
    public ModelState this[int index] { get; }
    public IEnumerator<ModelState> GetEnumerator();
    public ProcessedModelCollection Add(ModelState state);
    public ProcessedModelCollection AddRange(ProcessedModelCollection? collection);
}

public class PatchResult<T> : IResult<T>
{
    public string? Message { get; init; }
    public T? Model { get; init; }
    public ResultType ResultType { get; init; }
    public int Rows { get; init; }
    public bool Success { get; }
    public PatchResult();
    public PatchResult(T? model, int rows, ResultType resultType = ResultType.Success, string? message = null);
    public PatchResult(IResult<T> result, int rows = 0);
    public PatchResult(IResult result, T? model = default, int rows = 0);
}

public class PatchResult : IReadOnlyCollectionResult<ModelState>
{
    public int Created { get; }
    public int Deleted { get; }
    public IReadOnlyCollection<ModelState>? Items { get; }
    public string? Message { get; init; }
    public int Read { get; }
    public ResultType ResultType { get; init; }
    public int Rows { get; init; }
    public bool Success { get; }
    public int Unchanged { get; } // alias for Read
    public int Updated { get; }
    public PatchResult();
    public PatchResult(ProcessedModelCollection? items, int rows, ResultType resultType = ResultType.Success, string? message = null);
    public PatchResult(IResult<ProcessedModelCollection> result, int rows = 0);
    public int Count(Predicate<ModelState>? predicate = null);
    public IEnumerable<T> Get<T>(Predicate<ModelState>? predicate = null);
}
```

---

## `CoreOne.ModelPatch.Extensions` (in `CoreOne.ModelPatch`)

```csharp
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddModelPatch(this IServiceCollection services, Action<ModelOptions>? configure = null);
}

public static class DeltaExtensions
{
    public static Delta<TModel> ToDelta<TModel>(this TModel? model) where TModel : class, new();
    public static Delta<TEntity> ToDelta<TEntity>(this object? model) where TEntity : class, new();
    public static Delta<TEntity> ToDelta<TEntity>(this object? model, params string[] includedFields) where TEntity : class, new();
    public static Delta<TEntity> ToDelta<TEntity>(this object? model, params Expression<Func<TEntity, object?>>[] includedProperties) where TEntity : class, new();
    public static Delta<TEntity> ToDelta<TEntity>(this object? model, Action<Delta<TEntity>> configure) where TEntity : class, new();
    public static DeltaCollection<TModel> ToDeltaCollection<TModel>(this IEnumerable<TModel?>? models) where TModel : class, new();
}

public static class DataModelServiceExtensions
{
    public static Task<PatchResult> Patch<TContext, TModel>(this IDataModelService<TContext> service, TModel model, CancellationToken cancellationToken = default) where TContext : DbContext where TModel : class, new();
    public static Task<PatchResult> Patch<TContext, TModel>(this IDataModelService<TContext> service, TModel model, Action<Delta<TModel>> configure, CancellationToken cancellationToken = default) where TContext : DbContext where TModel : class, new();
    public static Task<PatchResult> Patch<TContext, TEntity, TDto>(this IDataModelService<TContext> service, TDto? dto, CancellationToken cancellationToken = default) where TContext : DbContext where TEntity : class, new();
    public static Task<PatchResult> Patch<TContext, TEntity, TDto>(this IDataModelService<TContext> service, TDto? dto, Action<Delta<TEntity>> configure, CancellationToken cancellationToken = default) where TContext : DbContext where TEntity : class, new();
    public static Task<PatchResult> Patch<TContext, TEntity, TDto>(this IDataModelService<TContext> service, TDto? dto, IEnumerable<Expression<Func<TEntity, object?>>> includedProperties, CancellationToken cancellationToken = default) where TContext : DbContext where TEntity : class, new();
    public static Task<PatchResult> Patch<TContext, TModel>(this IDataModelService<TContext> service, IEnumerable<TModel?> items, CancellationToken cancellationToken = default) where TContext : DbContext where TModel : class, new();
    public static Task<PatchResult> Patch<TContext, TModel>(this IDataModelService<TContext> service, IEnumerable<TModel?> items, Action<Delta<TModel>> configure, CancellationToken cancellationToken = default) where TContext : DbContext where TModel : class, new();
    public static Task<PatchResult> Patch<TContext, TEntity, TDto>(this IDataModelService<TContext> service, IEnumerable<TDto?> items, CancellationToken cancellationToken = default) where TContext : DbContext where TEntity : class, new();
    public static Task<PatchResult> Patch<TContext, TEntity, TDto>(this IDataModelService<TContext> service, IEnumerable<TDto?> items, IEnumerable<Expression<Func<TEntity, object?>>> includedProperties, CancellationToken cancellationToken = default) where TContext : DbContext where TEntity : class, new();
}

public static class DataContextExtensions
{
    public static Task<TransactionState> BeginTransaction<TContext>(this TContext context, CancellationToken cancellationToken = default) where TContext : DbContext;
    public static Task<TransactionState> BeginTransaction<TContext>(this TContext context, ILogger? logger, CancellationToken cancellationToken = default) where TContext : DbContext;
}

public readonly record struct DeltaFieldLookup(Delta Delta, Metadata Metadata);
public readonly record struct DeltaFieldMatch(bool Found, string Key, object? Value);

public static class ModelOptionExtensions
{
    public static string GetPreferredName(this ModelOptions options, Metadata meta);
    public static DeltaFieldMatch ResolveDeltaField(this ModelOptions options, DeltaFieldLookup lookup);
    public static ModelOptions AddKeyGenerator<TKey>(this ModelOptions options, IKeyGenerator<TKey> generator) where TKey : notnull;
}

public static class ModelOptionsJsonExtensions
{
    public static ModelOptions UseNewtonsoftJsonPropertyNames(this ModelOptions options);
    public static ModelOptions UseSystemTextJsonPropertyNames(this ModelOptions options);
    public static ModelOptions UseJsonPropertyNames(this ModelOptions options);
}

public static class ProcessedModelExtensions
{
    public static int Count(this IResult<ProcessedModelCollection> result, Predicate<ModelState>? predicate = null);
    public static IEnumerable<T> OfType<T>(this IResult<ProcessedModelCollection> result, Predicate<ModelState>? predicate = null);
}
```

---

## `CoreOne.ModelPatch.Models`, `Services`, `Plugins` (in `CoreOne.ModelPatch`)

```csharp
namespace CoreOne.ModelPatch.Models;
public sealed class TransactionState : IResult, IAsyncDisposable
{
    public bool IsDisposed { get; }
    public string? Message { get; }
    public ResultType ResultType { get; }
    public bool Success { get; }
    public TransactionState(IDbContextTransaction transaction);
    public TransactionState(string message);
    public static implicit operator bool(TransactionState state);
    public Task<IResult> Commit(CancellationToken cancellationToken = default);
    public Task Rollback(CancellationToken cancellationToken = default);
    public ValueTask DisposeAsync();
}

namespace CoreOne.ModelPatch.Services;
public class DataModelService<TContext> : BaseService, IDataModelService<TContext> where TContext : DbContext
{
    public TContext Context { get; }
    public DataModelService(IServiceProvider services, TContext context);
    public DataModelService(IServiceProvider services, TContext context, IOptions<ModelOptions> options);
    public Task<PatchResult> Patch<T>(Delta<T> delta, CancellationToken cancellationToken = default) where T : class, new();
    public Task<PatchResult> Patch<T>(DeltaCollection<T> items, CancellationToken cancellationToken = default) where T : class, new();
    public Task<PatchResult> PatchCollection(IEnumerable<object?> items, CancellationToken cancellationToken = default);
}

public class GuidGenerator : IKeyGenerator<Guid>
{
    public Guid Create();       // Guid.CreateVersion7()
    public KeyModel CreateKey();
}

public class StronglyTypedIdGenerator<T> : IKeyGenerator<T> where T : ICoreId<T>
{
    public T Create();          // requires ctor(Guid); wraps Guid.CreateVersion7()
    public KeyModel CreateKey();
}

public class PatchPluginProvider
{
    public PatchPluginProvider(IEnumerable<IPrePatchPlugin> prePatchPlugins, IEnumerable<IPostPatchPlugin> postPatchPlugins, ILogger<PatchPluginProvider> logger);
    public PatchPluginProvider(IEnumerable<IPrePatchPlugin> prePatchPlugins, IEnumerable<IPostPatchPlugin> postPatchPlugins, IOptions<ModelOptions> options, ILogger<PatchPluginProvider> logger);
    public bool HasPlugins { get; }
    public ValueTask<IResult> ExecutePrePatchPluginsAsync(ModelProcessContext context, CancellationToken cancellationToken = default);
    public ValueTask<IResult> ExecutePostPatchPluginsAsync(ModelProcessContext context, CancellationToken cancellationToken = default);
}

namespace CoreOne.ModelPatch.Plugins;
public class StrictPropertyValidationPlugin(IOptions<ModelOptions> options) : IPrePatchPlugin { public int Order => 1001; }
public class ConcurrencyTokenValidationPlugin(IOptions<ModelOptions> options) : IPrePatchPlugin { public int Order => 800; }
public class ModelAttributeValidationPlugin(IOptions<ModelOptions> options) : IPrePatchPlugin { public ModelAttributeValidationPlugin(); public int Order => 100; }
public class ModelStateValidationPlugin(IServiceProvider services) : IPostPatchPlugin { public int Order => 1000; }
```

---

## `CoreOne.ModelPatch.Tenants` (in `CoreOne.ModelPatch.Tenants`)

```csharp
namespace CoreOne.ModelPatch.Tenants;
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddTenantSupport(this IServiceCollection services, Action<TenantPluginOptions>? configure = null);
    public static IServiceCollection AddTenantSupport<TTenantProvider>(this IServiceCollection services, Action<TenantPluginOptions>? configure = null) where TTenantProvider : class, ITenantProvider;
}

public class TenantPluginOptions
{
    public HashSet<Type> MultiTenantEntityTypes { get; init; }
    public HttpContextTenantAccessor? TenantAccessor { get; set; }
    public bool FailOnTenantMismatch { get; set; } = true;
    [Obsolete("Use TenantAccessor instead.")] public HttpContextTenantAccessor? TenatAccessor { get; set; }
    [Obsolete("Use FailOnTenantMismatch instead.")] public bool ThrowOnTenantMismatch { get; set; }
}

public class HttpContextTenantProvider(IHttpContextAccessor httpContextAccessor, TenantPluginOptions options) : ITenantProvider
{
    public ValueTask<object?> GetTenantKey();
}

namespace CoreOne.ModelPatch.Tenants.Plugins;
public class TenantPrePatchPlugin : IPrePatchPlugin
{
    public int Order => 9999;
    public TenantPrePatchPlugin(ITenantProvider tenantProvider, TenantPluginOptions options, ILogger<TenantPrePatchPlugin> logger);
    public TenantPrePatchPlugin(ITenantProvider tenantProvider, TenantPluginOptions options, IOptions<ModelOptions> modelOptions, ILogger<TenantPrePatchPlugin> logger);
    public ValueTask<IResult> Execute(ModelProcessContext context, CancellationToken cancellationToken = default);
}

namespace CoreOne.ModelPatch.Tenants.Services;
public abstract class HttpContextTenantAccessor
{
    public object? GetTenantKey(HttpContext context);
    protected abstract object? OnGetTenantKey(HttpContext context);
}
public class UserClaimTenantAccessor(string claimType) : HttpContextTenantAccessor { }
public class HeaderTenantAccessor(string headerName) : HttpContextTenantAccessor { }
public class RouteParameterTenantAccessor(string parameterName) : HttpContextTenantAccessor { }
[Obsolete("Use HttpContextTenantAccessor instead.")] public abstract class HttpContexTenatAccessor : HttpContextTenantAccessor { }
[Obsolete("Use HeaderTenantAccessor instead.")] public class AuthorizationHeaderTenantAccessor(string headerName) : HeaderTenantAccessor(headerName) { }
```
