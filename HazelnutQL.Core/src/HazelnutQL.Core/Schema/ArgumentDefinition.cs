using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Schema;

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

    public object? DefaultValue { get; }

    public bool HasDefaultValue { get; }
}