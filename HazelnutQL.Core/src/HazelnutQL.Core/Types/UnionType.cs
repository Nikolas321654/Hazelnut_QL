using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

public class UnionType : IOutputType
{
    private readonly List<ObjectType> _possibleTypes = [];
    private readonly HashSet<ObjectType> _memberSet = new(ReferenceEqualityComparer.Instance);
    private bool _frozen;

    public UnionType(string name, Func<object, ObjectType?> resolveType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(resolveType);
        Name = name;
        ResolveType = resolveType;
    }

    public string Name { get; }

    public Func<object, ObjectType?> ResolveType { get; }

    public IReadOnlyList<ObjectType> PossibleTypes => _possibleTypes.AsReadOnly();

    internal void Freeze() => _frozen = true;

    public UnionType AddPossibleType(ObjectType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (_frozen)
        {
            throw new InvalidOperationException($"Cannot add member '{type.Name}' to union '{Name}' after it has been registered in a Schema.");
        }

        if (!_memberSet.Add(type))
        {
            throw new InvalidOperationException($"Union '{Name}' already contains type '{type.Name}'.");
        }

        _possibleTypes.Add(type);
        return this;
    }

    public bool Contains(ObjectType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _memberSet.Contains(type);
    }

    public override string ToString() => Name;
}
