using HazelnutQL.Core.AST;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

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

    public IReadOnlyDictionary<string, IGraphQLType> Types => _types.AsReadOnly();

    public IGraphQLType? GetType(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _types.GetValueOrDefault(name);
    }

    public IGraphQLType? ResolveType(TypeNode typeNode, int maxDepth = Execution.ExecutionLimits.DefaultMaxTypeDepth)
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
            NonNullTypeNode nonNull => nonNull.InnerType is not NonNullTypeNode
                && ResolveTypeCore(nonNull.InnerType, depth, maxDepth) is { } inner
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

                        if (argument.HasDefaultValue)
                        {
                            try
                            {
                                _ = Execution.ValueCoercer.CoerceRuntimeValue(argument.Type, argument.DefaultValue, argument.Name);
                            }
                            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
                            {
                                string detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                                throw new InvalidOperationException(
                                    $"Argument '{argument.Name}' on field '{obj.Name}.{field.Name}' has invalid default value for type '{argument.Type.Name}': {detail}",
                                    ex);
                            }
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
        return Unwrap(type) is ScalarType;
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
