using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

public class ArgumentDefinition
{
    public ArgumentDefinition(string name, IGraphQLType type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        Name = name;
        Type = type;
        HasDefaultValue = false;
        DefaultValue = null;
    }

    /// <summary>
    /// Initializes an argument definition with a default value.
    /// </summary>
    /// <param name="name">The GraphQL argument name.</param>
    /// <param name="type">The GraphQL input type.</param>
    /// <param name="defaultValue">
    /// The default value in its external C# representation, validated when the schema is built and coerced to
    /// <paramref name="type"/> whenever a request omits the argument.
    /// </param>
    public ArgumentDefinition(string name, IGraphQLType type, object? defaultValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        Name = name;
        Type = type;
        HasDefaultValue = true;
        DefaultValue = defaultValue;
    }

    public string Name { get; }

    public IGraphQLType Type { get; }

    /// <summary>
    /// Gets the external default value coerced to <see cref="Type"/> when a request omits this argument.
    /// </summary>
    public object? DefaultValue { get; }

    public bool HasDefaultValue { get; }
}
