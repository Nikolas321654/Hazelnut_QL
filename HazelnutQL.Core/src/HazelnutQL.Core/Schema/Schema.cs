using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Schema;

public class Schema
{
    private readonly Dictionary<string, IGraphQLType> _types = new(StringComparer.Ordinal);

    public Schema(ObjectType query, ObjectType? mutation = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        Query = query;
        Mutation = mutation;

        foreach (ScalarType scalar in ScalarTypes.All)
        {
            _types[scalar.Name] = scalar;
        }

        List<ObjectType> objectsToFreeze = [];
        List<UnionType> unionsToFreeze = [];

        Register(query, objectsToFreeze, unionsToFreeze);
        if (mutation is not null)
        {
            Register(mutation, objectsToFreeze, unionsToFreeze);
        }

        foreach (ObjectType obj in objectsToFreeze)
        {
            obj.Freeze();
        }

        foreach (UnionType union in unionsToFreeze)
        {
            union.Freeze();
        }
    }

    public ObjectType Query { get; }

    public ObjectType? Mutation { get; }

    public IReadOnlyDictionary<string, IGraphQLType> Types => _types;

    public IGraphQLType? GetType(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _types.GetValueOrDefault(name);
    }

    public IGraphQLType? ResolveType(TypeNode typeNode, int maxDepth = 64)
    {
        ArgumentNullException.ThrowIfNull(typeNode);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        return ResolveTypeCore(typeNode, 1, maxDepth);
    }

    private IGraphQLType? ResolveTypeCore(TypeNode typeNode, int depth, int maxDepth)
    {
        if (depth > maxDepth)
        {
            return null;
        }

        return typeNode switch
        {
            NamedTypeNode named => GetType(named.Name),
            ListTypeNode list => ResolveTypeCore(list.ElementType, depth + 1, maxDepth) is { } elem
                ? new ListType(elem)
                : null,
            NonNullTypeNode nonNull => ResolveTypeCore(nonNull.InnerType, depth + 1, maxDepth) is { } inner
                && inner is not NonNullType
                ? new NonNullType(inner)
                : null,
            _ => null
        };
    }

    private void Register(
        IGraphQLType type,
        List<ObjectType> objectsToFreeze,
        List<UnionType> unionsToFreeze)
    {
        type = Unwrap(type);
        if (_types.TryGetValue(type.Name, out IGraphQLType? existing))
        {
            if (!ReferenceEquals(existing, type))
            {
                throw new InvalidOperationException($"Schema contains two different types named '{type.Name}'.");
            }

            return;
        }

        _types[type.Name] = type;

        switch (type)
        {
            case ObjectType obj:
                objectsToFreeze.Add(obj);
                foreach (FieldDefinition field in obj.Fields.Values)
                {
                    if (!IsOutputType(field.Type))
                    {
                        throw new InvalidOperationException(
                            $"Field '{obj.Name}.{field.Name}' must have an output type, got '{field.Type.Name}'.");
                    }

                    Register(field.Type, objectsToFreeze, unionsToFreeze);
                    foreach (ArgumentDefinition argument in field.Arguments.Values)
                    {
                        if (!IsInputType(argument.Type))
                        {
                            throw new InvalidOperationException(
                                $"Argument '{argument.Name}' on field '{obj.Name}.{field.Name}' must have an input type, got '{argument.Type.Name}'.");
                        }

                        Register(argument.Type, objectsToFreeze, unionsToFreeze);
                    }
                }

                break;

            case UnionType union:
                if (union.PossibleTypes.Count == 0)
                {
                    throw new InvalidOperationException($"Union '{union.Name}' must have at least one member type.");
                }

                unionsToFreeze.Add(union);
                foreach (ObjectType member in union.PossibleTypes)
                {
                    Register(member, objectsToFreeze, unionsToFreeze);
                }

                break;
        }
    }

    public static bool IsInputType(IGraphQLType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Unwrap(type) is IInputType;
    }

    public static bool IsOutputType(IGraphQLType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Unwrap(type) is IOutputType;
    }

    public static IGraphQLType Unwrap(IGraphQLType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        while (true)
        {
            switch (type)
            {
                case NonNullType nn:
                    type = nn.InnerType;
                    break;
                case ListType list:
                    type = list.ElementType;
                    break;
                default:
                    return type;
            }
        }
    }
}
