using Newtonsoft.Json.Linq;
using System.ComponentModel.DataAnnotations.Schema;

namespace CoreOne.ModelPatch.Extensions;

internal static class ModelContextExtensions
{
    private static readonly Type ICollection = typeof(ICollection);
    private static readonly Type ICollectionT = typeof(ICollection<>);

    public static DataList<ModelContext, Delta> GetChildren(this ModelContext context, ModelOptions options, Delta delta)
    {
        var data = new DataList<ModelContext, Delta>();
        var children = context.Properties.Where(p => IsEntityCollectionType(p.Value.FPType));
        foreach (var child in children)
        {
            var match = options.ResolveDeltaField(new DeltaFieldLookup(delta, child.Value));
            if (match.Found && match.Value is JArray array)
            {
                var type = MetaType.GetUnderlyingType(child.Value.FPType);
                var key = new ModelContext(type, FindInverseProperty(child.Value, type));
                foreach (var entry in array)
                {
                    if (entry is not JObject)
                        continue;

                    var inner = entry.ToObject<Delta>();
                    if (inner is not null)
                        data.Add(key, inner);
                }
            }
        }
        return data;

        ModelLink FindInverseProperty(Metadata meta, Type modelType)
        {
            string? childLink = null;
            var parentLink = context.Keys.FirstOrDefault();
            var metas = MetaType.GetMetadatas(modelType);
            var inverse = meta.GetCustomAttribute<InversePropertyAttribute>();
            if (inverse is not null)
            {
                var other = metas.FirstOrDefault(p => p.Name.Matches(inverse.Property));
                var fk = other.GetCustomAttribute<ForeignKeyAttribute>();
                if (fk is not null)
                    childLink = fk.Name;
            }
            if (childLink is null)
            {
                var name = context.Type.Name;
                var test = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"{name}Id", $"{name}Key" };
                childLink = metas.FirstOrDefault(p => test.Contains(p.Name)).Name;
            }

            return new ModelLink(parentLink ?? [], childLink ?? string.Empty);
        }
    }

    public static List<List<Metadata>> GetPrimaryKeys(this ModelContext context) => [.. context.Keys.Select(p => p.Select(m => context.Properties.Get(m.Name))
        .ToList(p => p != Metadata.Empty))];

    public static IResult<Expression<Func<T, bool>>> GetPrimaryKeysExpression<T>(this ModelContext context, ModelOptions options, Delta delta)
    {
        if (context.IsValid)
        {
            var param = Expression.Parameter(typeof(T), "instance");
            var icore = typeof(ICoreId<,>);
            var body = context.Keys
                .Select(BuildKeyGroupValues)
                .Where(data => data is not null)
                .Aggregate((Expression?)null, BuildDataExpression!);
            var lambda = Expression.Lambda<Func<T, bool>>(body ?? Expression.Constant(false), param);
            return new Result<Expression<Func<T, bool>>>(lambda, true);

            Dictionary<string, object?>? BuildKeyGroupValues(List<ModelKey> keyGroup)
            {
                var resolved = new Dictionary<string, object?>(keyGroup.Count, MStringComparer.OrdinalIgnoreCase);
                var isSinglePrimaryKey = keyGroup.Count == 1 && keyGroup[0].IsPrimaryKey;
                foreach (var key in keyGroup)
                {
                    var meta = context.Properties.Get(key.Name);
                    if (meta == Metadata.Empty)
                        return null;

                    var match = options.ResolveDeltaField(new DeltaFieldLookup(delta, meta));
                    if (!match.Found)
                        return null;

                    var parsed = Types.Parse(meta.FPType, match.Value);
                    if (!parsed.Success || parsed.Model is null)
                        return null;

                    var val = parsed.Model;
                    var underlying = Nullable.GetUnderlyingType(meta.FPType) ?? meta.FPType;
                    if (val is Guid g && g == Guid.Empty)
                        return null;
                    if (underlying.Implements(icore) && Equals(val, underlying.GetDefault()))
                        return null;
                    if (isSinglePrimaryKey && underlying.IsValueType && Equals(val, underlying.GetDefault()))
                        return null;

                    resolved[meta.Name] = val;
                }

                return resolved.Count > 0 ? resolved : null;
            }
            Expression? BuildDataExpression(Expression? next, Dictionary<string, object?> data)
            {
                var expression = data.Aggregate((Expression?)null, BuildExpression);
                return next is null ? expression :
                   next is not null && expression is not null ?
                   Expression.OrElse(next, expression) : next;
            }
            Expression BuildExpression(Expression? next, KeyValuePair<string, object?> kp)
            {
                var member = Expression.Property(param, kp.Key);
                var constant = Expression.Constant(kp.Value, member.Type);
                var expression = Expression.Equal(member, constant);
                return next is null ? expression : Expression.AndAlso(next, expression);
            }
        }

        return new Result<Expression<Func<T, bool>>>(ResultType.Fail, $"{typeof(T).FullName} must have at least one Key property");
    }

    public static IResult<Expression<Func<T, bool>>> GetPrimaryKeysExpression<T>(this ModelProcessContext context, ModelOptions options) where T : class, new() => context.Context.GetPrimaryKeysExpression<T>(options, context.Delta);

    private static bool IsEntityCollectionType(Type? type)
    {
        if (!IsCollectionType(type))
            return false;

        var elementType = MetaType.GetUnderlyingType(type!);
        return elementType is not null && elementType.IsClass && elementType != Types.String && elementType != Types.Object;
    }

    private static bool IsCollectionType(Type? type) => type is not null && (
            (type.IsGenericType && type.GetGenericTypeDefinition() == ICollectionT) // Direct match for generic ICollection<T>
            || ICollection.IsAssignableFrom(type) // Implements non-generic ICollection
            || type.GetInterfaces() // Implements ICollection<T>
                .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == ICollectionT));
}