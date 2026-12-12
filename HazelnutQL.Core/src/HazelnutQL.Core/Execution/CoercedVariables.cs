namespace HazelnutQL.Core.Execution;

/// <summary>
/// Represents a validated and coerced set of GraphQL operation variables produced by <see cref="VariableCoercer"/>.
/// </summary>
public sealed class CoercedVariables
{
    private readonly IReadOnlyDictionary<string, object?> _values;

    internal static CoercedVariables Empty { get; } =
        new(new Dictionary<string, object?>(StringComparer.Ordinal));

    internal CoercedVariables(IReadOnlyDictionary<string, object?> values)
    {
        _values = values;
    }

    public int Count => _values.Count;

    public object? this[string name] => _values[name];

    public bool ContainsKey(string name) => _values.ContainsKey(name);

    public bool TryGetValue(string name, out object? value) => _values.TryGetValue(name, out value);
}
