using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

public class ObjectType : IOutputType
{
    private readonly Dictionary<string, FieldDefinition> _fields = new(StringComparer.Ordinal);
    private bool _frozen;

    public ObjectType(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }

    public IReadOnlyDictionary<string, FieldDefinition> Fields => _fields.AsReadOnly();

    internal void Freeze() => _frozen = true;

    public ObjectType AddField(FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (_frozen)
        {
            throw new InvalidOperationException($"Cannot add field '{field.Name}' to type '{Name}' after it has been registered in a Schema.");
        }

        if (!_fields.TryAdd(field.Name, field))
        {
            throw new InvalidOperationException($"Type '{Name}' already defines field '{field.Name}'.");
        }

        return this;
    }

    public override string ToString() => Name;
}
