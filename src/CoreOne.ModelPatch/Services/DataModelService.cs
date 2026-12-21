using CoreOne.Threading.Tasks;
using CoreOne.ModelPatch.Plugins;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace CoreOne.ModelPatch.Services;

public class DataModelService<TContext> : BaseService, IDataModelService<TContext> where TContext : DbContext
{
    protected const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
    protected static readonly ConcurrentDictionary<Type, InvokeCallback> LutProcessModel = new(1, 50);
    protected static readonly Type SetType = typeof(DbSet<>);
    private readonly PatchPluginProvider _pluginProvider = default!;
    private IServiceProvider _services = default!;
    /// <summary>
    /// Context of type TContext to perform operations on
    /// </summary>
    public TContext Context { get; }
    protected Type ContextType { get; }
    protected ModelOptions Options { get; init; } = default!;
    protected Data<Type, object> Sets { get; init; } = [];

    /// <summary>
    /// Initializes the service with default options from DI container
    /// </summary>
    /// <param name="services">Service provider for dependency injection</param>
    /// <param name="context">EF Core database context</param>
    public DataModelService(IServiceProvider services, TContext context) : this(services, context, services.GetRequiredService<IOptions<ModelOptions>>()) { }

    /// <summary>
    /// Initializes the service with explicit configuration
    /// </summary>
    /// <param name="services">Service provider for dependency injection</param>
    /// <param name="context">EF Core database context</param>
    /// <param name="options">Configuration for patch behavior</param>
    public DataModelService(IServiceProvider services, TContext context, IOptions<ModelOptions> options) : base(services)
    {
        var dbsets = MetaType.GetMetadatas(typeof(TContext), Flags);
        ContextType = typeof(TContext);
        Context = context;
        Options = options.Value ?? new();
        _services = services;

        // Try to get PatchPluginProvider if registered, otherwise provide a no-op
        var provider = services.GetService<PatchPluginProvider>();
        if (provider is null)
        {
            // Create provider with core validation plugins for backward compatibility when AddModelPatch isn't used.
            var logger = services.GetRequiredService<ILogger<PatchPluginProvider>>();
            var prePatch = new IPrePatchPlugin[] {
                new StrictPropertyValidationPlugin(options),
                new ConcurrencyTokenValidationPlugin(options),
                new ModelAttributeValidationPlugin(options)
            };
            var postPatch = new IPostPatchPlugin[] {
                new ModelStateValidationPlugin(services)
            };
            provider = new PatchPluginProvider(prePatch, postPatch, options, logger);
        }
        _pluginProvider = provider;
        var sets = dbsets.Where(p => p.FPType.IsGenericType && p.FPType.GetGenericTypeDefinition() == SetType);
        Sets = sets.ToData(p => p.FPType.GetGenericArguments()[0], p => p.GetValue(context)!);
    }

    /// <summary>
    /// Applies a partial update to a single entity, processing nested relationships automatically
    /// </summary>
    /// <typeparam name="T">Entity type to patch</typeparam>
    /// <param name="delta">Partial data containing only properties to update</param>
    /// <param name="cancellationToken">Cancellation token for async operation</param>
    /// <returns>Collection of all entities created or updated during the operation</returns>
    public Task<PatchResult> Patch<T>(Delta<T> delta, CancellationToken cancellationToken = default) where T : class, new()
    {
        return ProcessPatch(ct => ProcessUnknownModel(new ModelPatchRequest(typeof(T), delta, new()), ct), cancellationToken);
    }

    /// <summary>
    /// Applies partial updates to multiple entities of the same type in a single transaction
    /// </summary>
    /// <typeparam name="T">Entity type to patch</typeparam>
    /// <param name="items">Collection of deltas to process</param>
    /// <param name="cancellationToken">Cancellation token for async operation</param>
    /// <returns>Collection of all entities created or updated during the operation</returns>
    public Task<PatchResult> Patch<T>(DeltaCollection<T> items, CancellationToken cancellationToken = default) where T : class, new()
    {
        var type = typeof(T);
        return ProcessPatch(ct => {
            var updated = new ProcessedModelCollection();
            IResult<ProcessedModelCollection> result = new Result<ProcessedModelCollection>(updated);
            return items.AggregateResultAsync(result, (_, item) => ProcessUnknownModel(new ModelPatchRequest(type, item, new()), ct)
                .SelectAsync(p => updated.AddRange(p)));
        }, cancellationToken);
    }

    /// <summary>
    /// Applies partial updates to a heterogeneous collection of entities in a single transaction
    /// </summary>
    /// <param name="items">Mixed collection of different entity types to patch</param>
    /// <param name="cancellationToken">Cancellation token for async operation</param>
    /// <returns>Collection of all entities created or updated during the operation</returns>
    public Task<PatchResult> PatchCollection(IEnumerable<object?> items, CancellationToken cancellationToken = default)
    {
        var materialized = items.ExcludeNulls().ToList();
        return ProcessPatch(ct => {
            var models = new ProcessedModelCollection();
            IResult<ProcessedModelCollection> result = new Result<ProcessedModelCollection>(models);
            return materialized.AggregateResultAsync(result, (_, item) => ProcessUnknownModel(new ModelPatchRequest(item.GetType(), ToDelta(item), new()), ct)
                .SelectAsync(p => models.AddRange(p)));
        }, cancellationToken);

        static Delta ToDelta(object instance)
        {
            return NJson.Deserialize<Delta>(NJson.Serialize(instance)) ?? [];
        }
    }

    protected Task<PatchResult<T>> Process<T>(Func<Task<IResult<T>>> callback, CancellationToken cancellationToken = default)
    {
        return Process(_ => callback(), cancellationToken);
    }

    protected async Task<PatchResult<T>> Process<T>(Func<CancellationToken, Task<IResult<T>>> callback, CancellationToken cancellationToken = default)
    {
        var strategy = Context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(callback, async (db, state, ct) => {
            await using var transaction = await Context.BeginTransaction(ct).ConfigureAwait(false);
            if (!transaction.Success)
            {
                LogResult(transaction, "Failed processing patch");
                return new PatchResult<T>(transaction);
            }

            try
            {
                var result = await state(ct).ConfigureAwait(false);
                if (!result.Success)
                {
                    await transaction.Rollback(ct).ConfigureAwait(false);
                    LogResult(result, "Failed processing patch");
                    return new PatchResult<T>(result);
                }

                var rows = await Context.SaveChangesAsync(ct).ConfigureAwait(false);
                var commitResult = await transaction.Commit(ct).ConfigureAwait(false);
                if (!commitResult.Success)
                {
                    LogResult(commitResult, "Failed committing patch transaction");
                    return new PatchResult<T>(commitResult);
                }

                return new PatchResult<T>(result, rows);
            }
            catch (Exception ex)
            {
                await transaction.Rollback(ct).ConfigureAwait(false);
                Logger?.LogEntryX(ex, "Unable to save transaction");
                var result = Result.FromException<T>(ex);
                LogResult(result, "Failed processing patch");
                return new PatchResult<T>(result);
            }
        }, null, cancellationToken);
    }

    private static InvokeCallback GetProcessModelInvoke(Type type) => LutProcessModel.GetOrAdd(type, p => {
        var method = typeof(DataModelService<TContext>).GetMethod(nameof(ProcessModel), BindingFlags.NonPublic | BindingFlags.Instance);
        method = method?.MakeGenericMethod(p);
        return MetaType.GetInvokeMethod(method);
    });

    private (NamedKey key, T model) PatchModel<T>(PatchModelRequest<T> request) where T : notnull
    {
        var (context, model, delta, parentKey, isnew) = request;
        var modelKey = new NamedKey();
        var icore = typeof(ICoreId<,>);
        var primaryKeyNames = context.Keys
            .SelectMany(p => p.Where(k => k.IsPrimaryKey).Select(k => k.Name))
            .ToHashSet(MStringComparer.OrdinalIgnoreCase);
        var ignore = new HashSet<string>(Options.IgnoreFields.Get(context.Type) ?? [], MStringComparer.OrdinalIgnoreCase);
        ignore.AddRange(context.ConcurrencyTokens.Select(p => p.Name));
        ignore.AddRange(primaryKeyNames);

        context.Properties.Where(p => !ignore.Contains(p.Key) && IsPatchableProperty(p.Value.FPType))
            .Select(p => p.Value)
            .Each(ProcessProperty);
        primaryKeyNames
            .Select(name => context.Properties.Get(name))
            .Where(meta => meta != Metadata.Empty)
            .Each(CheckPrimaryKeys);

        return (modelKey, model);

        bool IsPatchableProperty(Type propertyType)
        {
            var underlying = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
            return underlying.IsEnum || propertyType.IsPrimitive() || underlying.Implements(icore);
        }
        void ProcessProperty(Metadata metadata)
        {
            var comparer = Options.Comparer.Get(metadata.FPType);
            var match = Options.ResolveDeltaField(new DeltaFieldLookup(delta, metadata));
            if (match.Found)
            {
                var nextValue = Types.Parse(metadata.FPType, match.Value);
                if (nextValue.Success && comparer?.Equals(nextValue.Model, metadata.GetValue(model)) != true)
                    metadata.SetValue(model, nextValue.Model);
            }
            if (context.Link is not null && metadata.Name.Matches(context.Link.ChildProperty) && context.Link.ParentProperties.Any(p => parentKey.ContainsKey(p.Name)))
            {
                context.Link.ParentProperties
                    .Where(p => parentKey.ContainsKey(p.Name))
                    .Each(key => metadata.SetValue(model, parentKey[key.Name]));
            }
        }
        void CheckPrimaryKeys(Metadata metadata)
        {
            var key = metadata.GetValue(model);
            var resolvedType = Nullable.GetUnderlyingType(metadata.FPType) ?? metadata.FPType;
            var isGuidOrCoreId = resolvedType == Types.Guid || resolvedType.Implements(icore);
            var isEmptyKey = key is null
                || (key is Guid pkey && pkey == Guid.Empty)
                || (metadata.FPType.IsValueType && Equals(key, metadata.FPType.GetDefault()));

            var isLinkedFromParent = false;
            if (context.Link is not null && metadata.Name.Matches(context.Link.ChildProperty) && context.Link.ParentProperties.Any(p => parentKey.ContainsKey(p.Name)))
            {
                context.Link.ParentProperties
                    .Where(p => parentKey.ContainsKey(p.Name))
                    .Each(parent => {
                        key = parentKey[parent.Name];
                        metadata.SetValue(model, key);
                        isLinkedFromParent = true;
                    });
            }

            if (!isLinkedFromParent && (isnew || isEmptyKey))
            {
                var match = Options.ResolveDeltaField(new DeltaFieldLookup(delta, metadata));
                if (match.Found)
                {
                    var parsed = Types.Parse(metadata.FPType, match.Value);
                    var isParsedValid = parsed.Success
                        && parsed.Model is not null
                        && !(parsed.Model is Guid g && g == Guid.Empty)
                        && !(resolvedType.Implements(icore) && Equals(parsed.Model, resolvedType.GetDefault()));
                    if (isParsedValid)
                    {
                        key = parsed.Model;
                    }
                    else
                    {
                        key = TryGenerateKey(metadata.FPType, isGuidOrCoreId) ?? key;
                    }
                }
                else if (isEmptyKey)
                {
                    key = TryGenerateKey(metadata.FPType, isGuidOrCoreId) ?? key;
                }

                if (key is not null)
                    metadata.SetValue(model, key);
            }

            if (key is not null)
                modelKey.Set(metadata.Name, key);
        }
        object? TryGenerateKey(Type keyType, bool required)
        {
            var generator = Options.TryGetKeyGenerator(new KeyGeneratorLookup(_services, keyType));
            if (generator is not null)
                return generator.CreateKey().Model;

            return required
                ? throw new InvalidOperationException($"Key generator is not currently registered for type {keyType.Name}")
                : null;
        }
    }

    private Task<IResult<ProcessedModelCollection>> ProcessChildrenModels(ChildrenProcessRequest request, CancellationToken cancellationToken)
    {
        var models = new ProcessedModelCollection();
        IResult<ProcessedModelCollection> result = new Result<ProcessedModelCollection>(models);
        return request.Context.GetChildren(Options, request.Delta)
                .AggregateResultAsync(result, (_, child) =>
                  child.Value.AggregateResultAsync(_, async (__, inner) => await ProcessUnknownModel(new ModelPatchRequest(child.Key, inner, request.ParentKey), cancellationToken)
                    .SelectAsync(p => models.AddRange(p))));
    }

    private async Task<IResult<ProcessedModelCollection>> ProcessModel<T>(ModelPatchRequest request, CancellationToken cancellationToken) where T : class, new()
    {
        var (context, delta, parentKey) = request;
        var type = typeof(T);
        var set = (DbSet<T>?)Sets.Get(type);
        return set is not null ?
            await context.GetPrimaryKeysExpression<T>(Options, delta)
                .SelectResultAsync(ProcessExpression) :
            Result.Fail<ProcessedModelCollection>($"{ContextType} does not contain DbSet of type {type.FullName}");

        async Task<IResult<ProcessedModelCollection>> ProcessExpression(Expression<Func<T, bool>> expression)
        {
            T? localSource = null;
            T? source = null;
            if (expression.Body is not ConstantExpression { Value: false })
            {
                localSource = set.Local.AsQueryable().FirstOrDefault(expression);
                source = await set.FirstOrDefaultAsync(expression, cancellationToken).ConfigureAwait(false);
            }
            var isLocalOnly = localSource is not null && source is null;
            var existing = source ?? localSource;
            var isnew = existing is null;

            // Execute pre-patch plugins
            var processContext = new ModelProcessContext(context, delta, existing ?? new(), isnew ? CrudType.Created : CrudType.Updated);
            var prePatchResult = await _pluginProvider.ExecutePrePatchPluginsAsync(processContext, cancellationToken).ConfigureAwait(false);
            if (!prePatchResult.Success)
                return Result.Fail<ProcessedModelCollection>(prePatchResult.Message);

            var models = new ProcessedModelCollection();
            var (key, model) = PatchModel(new PatchModelRequest<object>(context, processContext.Model, processContext.Delta, parentKey, isnew));

            // Execute post-patch plugins
            var postPatchResult = await _pluginProvider.ExecutePostPatchPluginsAsync(processContext, cancellationToken).ConfigureAwait(false);
            if (!postPatchResult.Success)
                return Result.Fail<ProcessedModelCollection>(postPatchResult.Message);

            models.Add(new ModelState(model, processContext.State));
            if (isnew)
            {
                set.Add((T)model);
            }
            else if (!isLocalOnly && Context.Entry(model).State == EntityState.Detached)
            {
                set.Update((T)model);
            }

            var next = await ProcessChildrenModels(new ChildrenProcessRequest(processContext.Context, processContext.Delta, key), cancellationToken).ConfigureAwait(false);
            return next.Select(p => models.AddRange(p));
        }
    }

    private async Task<PatchResult> ProcessPatch(Func<CancellationToken, Task<IResult<ProcessedModelCollection>>> callback, CancellationToken cancellationToken = default)
    {
        var result = await Process(callback, cancellationToken).ConfigureAwait(false);
        return new PatchResult(result, result.Rows);
    }

    private async Task<IResult<ProcessedModelCollection>> ProcessUnknownModel(ModelPatchRequest request, CancellationToken cancellationToken = default)
    {
        if (!Sets.ContainsKey(request.Context.Type))
            return Result.Fail<ProcessedModelCollection>($"{ContextType} does not contain DbSet of type {request.Context}");
        if (cancellationToken.IsCancellationRequested)
            return Result.Fail<ProcessedModelCollection>("Token has been cancelled");

        var callback = GetProcessModelInvoke(request.Context.Type);
        var oresult = await callback.InvokeAsync(this, [request, cancellationToken]);
        return oresult is IResult<ProcessedModelCollection> result ? result : Result.Fail<ProcessedModelCollection>("Unknown errors");
    }

    private sealed record ChildrenProcessRequest(ModelContext Context, Delta Delta, NamedKey ParentKey);
    private sealed record ModelPatchRequest(ModelContext Context, Delta Delta, NamedKey ParentKey);
    private sealed record PatchModelRequest<T>(ModelContext Context, T Model, Delta Delta, NamedKey ParentKey, bool IsNew) where T : notnull;
}