using Microsoft.Extensions.Options;

namespace CoreOne.ModelPatch.Plugins;

/// <summary>
/// Validates optimistic concurrency tokens for updates.
/// </summary>
public class ConcurrencyTokenValidationPlugin(IOptions<ModelOptions> options) : IPrePatchPlugin
{
    private readonly ModelOptions _options = options.Value ?? new();
    public int Order => 800;

    public ValueTask<IResult> Execute(ModelProcessContext context, CancellationToken cancellationToken = default)
    {
        if (context.State != CrudType.Updated)
            return ValueTask.FromResult(Result.Ok);

        var modelContext = context.Context;
        if (modelContext.ConcurrencyTokens.Count == 0)
            return ValueTask.FromResult(Result.Ok);

        var providedTokens = modelContext.ConcurrencyTokens
            .Select(token => (Token: token, Match: _options.ResolveDeltaField(new DeltaFieldLookup(context.Delta, token))))
            .Where(item => item.Match.Found)
            .ToList();

        if (_options.RequireConcurrencyTokenForUpdates && providedTokens.Count == 0)
            return ValueTask.FromResult(Result.Fail($"Concurrency token is required for updates to {context.Type.Name}"));

        if (!_options.ValidateConcurrencyTokens || providedTokens.Count == 0)
            return ValueTask.FromResult(Result.Ok);

        foreach (var (token, match) in providedTokens)
        {
            var expected = token.GetValue(context.Model);
            var converted = ConvertTokenValue(token.FPType, match.Value);
            if (!converted.Success)
                return ValueTask.FromResult(Result.Fail($"Invalid concurrency token format for {context.Type.Name}.{token.Name}"));

            if (!TokenEquals(new TokenComparison(token.FPType, expected, converted.Model)))
                return ValueTask.FromResult(Result.Fail($"Concurrency token mismatch for {context.Type.Name}.{token.Name}"));
        }

        return ValueTask.FromResult(Result.Ok);
    }

    private static IResult<object?> ConvertTokenValue(Type type, object? value)
    {
        if (value is null)
            return new Result<object?>(null, true);

        if (type == typeof(byte[]))
        {
            if (value is byte[] bytes)
                return new Result<object?>(bytes, true);
            if (value is IEnumerable<byte> sequence)
                return new Result<object?>(sequence.ToArray(), true);
            if (value is string encoded)
            {
                var buffer = new byte[encoded.Length];
                return Convert.TryFromBase64String(encoded, buffer, out var bytesWritten)
                    ? new Result<object?>(buffer[..bytesWritten], true)
                    : Result.Fail<object?>("Invalid Base64 concurrency token");
            }

            return Result.Fail<object?>("Unsupported byte[] concurrency token value");
        }

        var parsed = Types.Parse(type, value);
        return parsed.Success
            ? new Result<object?>(parsed.Model, true)
            : Result.Fail<object?>("Unable to parse concurrency token");
    }

    private static bool TokenEquals(TokenComparison comparison)
    {
        if (comparison.Left is null && comparison.Right is null)
            return true;
        if (comparison.Left is null || comparison.Right is null)
            return false;

        if (comparison.TokenType == typeof(byte[]))
            return comparison.Left is byte[] leftBytes && comparison.Right is byte[] rightBytes && leftBytes.SequenceEqual(rightBytes);

        return Equals(comparison.Left, comparison.Right);
    }

    private readonly record struct TokenComparison(Type TokenType, object? Left, object? Right);
}