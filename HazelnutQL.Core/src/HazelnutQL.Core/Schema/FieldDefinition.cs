using HazelnutQL.Core.Execution.Interfaces;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

public class FieldDefinition
{
    public FieldDefinition(
        string name,
        IGraphQLType type,
        Func<IResolveFieldContext, ValueTask<object?>>? resolver = null,
        IEnumerable<ArgumentDefinition>? arguments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        Name = name;
        Type = type;
        Resolver = resolver;

        Dictionary<string, ArgumentDefinition> args = new(StringComparer.Ordinal);
        foreach (ArgumentDefinition argument in arguments ?? [])
        {
            ArgumentNullException.ThrowIfNull(argument);
            if (!args.TryAdd(argument.Name, argument))
            {
                throw new ArgumentException($"Duplicate argument '{argument.Name}' on field '{name}'.", nameof(arguments));
            }
        }

        Arguments = args;
    }

    public string Name { get; }

    public IGraphQLType Type { get; }

    /// <summary>
    /// Gets the explicit resolver delegate for this field, or <see langword="null"/> to use the default resolver.
    /// The default resolver reads <see cref="IReadOnlyDictionary{TKey, TValue}"/>, <see cref="IDictionary{TKey, TValue}"/>,
    /// or <see cref="System.Text.Json.JsonElement"/> objects by field name.
    /// For list fields, resolvers may return any <see cref="System.Collections.IEnumerable"/> except strings and dictionaries,
    /// or a <see cref="System.Text.Json.JsonElement"/> array.
    /// Only cancellation of the request's own <see cref="System.Threading.CancellationToken"/> aborts the request;
    /// other exceptions (including resolver timeouts throwing <see cref="TaskCanceledException"/>) become field execution errors.
    /// </summary>
    public Func<IResolveFieldContext, ValueTask<object?>>? Resolver { get; }

    public IReadOnlyDictionary<string, ArgumentDefinition> Arguments { get; }
}
