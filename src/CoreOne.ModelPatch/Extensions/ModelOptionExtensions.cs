namespace CoreOne.ModelPatch.Extensions;

public readonly record struct DeltaFieldLookup(Delta Delta, Metadata Metadata);

public readonly record struct DeltaFieldMatch(bool Found, string Key, object? Value);

public static class ModelOptionExtensions
{
    public static string GetPreferredName(this ModelOptions options, Metadata meta)
    {
        return options.NameResolver?.Invoke(meta) ?? meta.Name;
    }

    /// <summary>
    /// Resolves a field value from a delta by checking the configured preferred name first, then falling back to the CLR property name.
    /// </summary>
    public static DeltaFieldMatch ResolveDeltaField(this ModelOptions options, DeltaFieldLookup lookup)
    {
        var preferredName = options.GetPreferredName(lookup.Metadata);
        if (lookup.Delta.TryGetValue(preferredName, out var preferredValue))
            return new DeltaFieldMatch(true, preferredName, preferredValue);

        if (!string.Equals(preferredName, lookup.Metadata.Name, StringComparison.OrdinalIgnoreCase) &&
            lookup.Delta.TryGetValue(lookup.Metadata.Name, out var clrValue))
        {
            return new DeltaFieldMatch(true, lookup.Metadata.Name, clrValue);
        }

        return new DeltaFieldMatch(false, preferredName, null);
    }

    /// <summary>
    /// Registers a per-type key generator that takes precedence over DI <see cref="IKeyGenerator{TKey}"/> registrations.
    /// </summary>
    public static ModelOptions AddKeyGenerator<TKey>(this ModelOptions options, IKeyGenerator<TKey> generator) where TKey : notnull
    {
        options.KeyGenerators[typeof(TKey)] = generator;
        return options;
    }

    /// <summary>
    /// Resolves the best key generator for <paramref name="keyType"/> using the following order:
    /// <list type="number">
    ///   <item><see cref="ModelOptions.KeyGenerators"/> registry (explicit per-type)</item>
    ///   <item>DI open-generic <c>IKeyGenerator&lt;TKey&gt;</c></item>
    /// </list>
    /// </summary>
    internal static IKeyGenerator? TryGetKeyGenerator(this ModelOptions options, KeyGeneratorLookup lookup)
    {
        var resolvedType = Nullable.GetUnderlyingType(lookup.KeyType) ?? lookup.KeyType;
        if (options.KeyGenerators.TryGetValue(lookup.KeyType, out var registered))
            return registered;
        if (resolvedType != lookup.KeyType && options.KeyGenerators.TryGetValue(resolvedType, out var underlyingRegistered))
            return underlyingRegistered;

        try
        {
            var genericType = typeof(IKeyGenerator<>).MakeGenericType(resolvedType);
            return lookup.Services.GetService(genericType) as IKeyGenerator;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

internal readonly record struct KeyGeneratorLookup(IServiceProvider Services, Type KeyType);