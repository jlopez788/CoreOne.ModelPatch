using Microsoft.Extensions.Options;
using System.Runtime.CompilerServices;

namespace CoreOne.ModelPatch.Services;

/// <summary>
/// Manages the plugin pipeline for model patching.
/// Collects plugins from DI and executes them in order during patch operations.
/// </summary>
public class PatchPluginProvider
{
    private readonly ILogger<PatchPluginProvider> _logger;
    private readonly ICollection<IPostPatchPlugin> _postPatchPlugins;
    private readonly ICollection<IPrePatchPlugin> _prePatchPlugins;

    public PatchPluginProvider(
        IEnumerable<IPrePatchPlugin> prePatchPlugins,
        IEnumerable<IPostPatchPlugin> postPatchPlugins,
        ILogger<PatchPluginProvider> logger)
        : this(prePatchPlugins, postPatchPlugins, Options.Create(new ModelOptions()), logger)
    { }

    public PatchPluginProvider(
        IEnumerable<IPrePatchPlugin> prePatchPlugins,
        IEnumerable<IPostPatchPlugin> postPatchPlugins,
        IOptions<ModelOptions> options,
        ILogger<PatchPluginProvider> logger)
    {
        var excluded = options.Value?.ExcludePlugins ?? [];
        _logger = logger;
        _prePatchPlugins = [.. prePatchPlugins.Where(p => !IsExcluded(p, excluded)).OrderByDescending(p => p.Order)];
        _postPatchPlugins = [.. postPatchPlugins.Where(p => !IsExcluded(p, excluded)).OrderByDescending(p => p.Order)];
    }

    /// <summary>
    /// Returns whether any plugins are registered.
    /// </summary>
    public bool HasPlugins => _prePatchPlugins.Count != 0 || _postPatchPlugins.Count != 0;

    /// <summary>
    /// Executes all registered post-patch plugins.
    /// </summary>
    public ValueTask<IResult> ExecutePostPatchPluginsAsync(ModelProcessContext context, CancellationToken cancellationToken = default)
    {
        return ExecutePlugins(new PluginExecutionRequest<IPostPatchPlugin>(
            _postPatchPlugins,
            context.Type.Name,
            (plugin, ct) => plugin.Execute(context, ct),
            nameof(ExecutePostPatchPluginsAsync)), cancellationToken);
    }

    /// <summary>
    /// Executes all registered pre-patch plugins.
    /// </summary>
    public ValueTask<IResult> ExecutePrePatchPluginsAsync(ModelProcessContext context, CancellationToken cancellationToken = default)
    {
        return ExecutePlugins(new PluginExecutionRequest<IPrePatchPlugin>(
            _prePatchPlugins,
            context.Type.Name,
            (plugin, ct) => plugin.Execute(context, ct),
            nameof(ExecutePrePatchPluginsAsync)), cancellationToken);
    }

    private async ValueTask<IResult> ExecutePlugins<T>(PluginExecutionRequest<T> request, CancellationToken cancellationToken) where T : notnull
    {
        return await request.Plugins.AggregateResultAsync(Result.Ok, async (_, plugin) => await ProcessPlugin(plugin));

        async ValueTask<IResult> ProcessPlugin(T plugin)
        {
            try
            {
                if (cancellationToken.IsCancellationRequested)
                    return Result.Fail("Task cancellation");

                _logger.LogDebug("Executing {name} plugin: {PluginType}", request.PhaseName, plugin.GetType().Name);
                var result = await request.Callback.Invoke(plugin, cancellationToken).ConfigureAwait(false);
                if (!result.Success)
                {
                    _logger.LogWarning("{name} plugin {PluginType} failed for entity {EntityType}: {Message}", request.PhaseName, plugin.GetType().Name, request.EntityName, result.Message);
                    return result;
                }
            }
            catch (Exception ex)
            {
                _logger.LogEntryX(ex, "{name} plugin {PluginType} failed for entity {EntityType}", request.PhaseName, plugin.GetType().Name, request.EntityName);
                return Result.FromException(ex);
            }

            return Result.Ok;
        }
    }

    private static bool IsExcluded(object plugin, HashSet<Type> excluded)
    {
        if (excluded.Count == 0)
            return false;

        var type = plugin.GetType();
        return excluded.Contains(type) || excluded.Any(e => e.IsAssignableFrom(type));
    }

    private sealed record PluginExecutionRequest<T>(
        IEnumerable<T> Plugins,
        string EntityName,
        Func<T, CancellationToken, ValueTask<IResult>> Callback,
        [CallerMemberName] string PhaseName = "") where T : notnull;
}