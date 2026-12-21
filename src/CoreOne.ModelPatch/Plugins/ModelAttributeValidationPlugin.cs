using Microsoft.Extensions.Options;

namespace CoreOne.ModelPatch.Plugins;

public class ModelAttributeValidationPlugin(IOptions<ModelOptions> options) : IPrePatchPlugin
{
    private readonly ModelOptions _options = options.Value ?? new();

    public ModelAttributeValidationPlugin() : this(Options.Create(new ModelOptions())) { }

    public int Order => 100;
    private record Info(Metadata Property, PatchRestrictAttribute Attribute);

    public ValueTask<IResult> Execute(ModelProcessContext context, CancellationToken cancellationToken = default)
    {
        if (context.State == CrudType.Updated)
        {
            var properties = (from prop in context.Context.Properties
                              let attribute = prop.Value.GetCustomAttribute<PatchRestrictAttribute>()
                              where attribute is not null
                              select new Info(prop.Value, attribute)).ToList();
            if (properties.Count > 0)
            {
                foreach (var property in properties)
                {
                    var match = _options.ResolveDeltaField(new DeltaFieldLookup(context.Delta, property.Property));
                    if (!match.Found)
                        continue;

                    if (property.Attribute.Scope == PatchRestrictionType.DenyUpdateSilently)
                    {
                        context.Delta.Remove(match.Key);
                        context.Delta.Remove(property.Property.Name);
                    }
                    else if (property.Attribute.Scope == PatchRestrictionType.DenyUpdateBadRequest)
                    {
                        return ValueTask.FromResult(Result.Fail($"Property {property.Property.Name} is not allowed to be updated."));
                    }
                }
            }
        }

        return ValueTask.FromResult(Result.Ok);
    }
}