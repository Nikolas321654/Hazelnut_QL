using HazelnutQL.Core.Execution.Interfaces;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

public static class TypeExtensions
{
    public static NonNullType NonNull(this IGraphQLType type) => new(type);

    public static ListType ListOf(this IGraphQLType type) => new(type);
}

public sealed class ObjectTypeBuilder
{
    private readonly ObjectType _type;

    internal ObjectTypeBuilder(ObjectType type) => _type = type;

    /// <summary>
    /// Adds an asynchronous field to the object type.
    /// </summary>
    /// <param name="name">The GraphQL field name.</param>
    /// <param name="type">The field's GraphQL output type.</param>
    /// <param name="resolver">
    /// Optional resolver returning a scalar, list (<see cref="System.Collections.IEnumerable"/> except strings/dictionaries, or JSON array),
    /// object (dictionary, <see cref="System.Text.Json.JsonElement"/> object, or custom object for explicit sub-resolvers), or union value.
    /// When <see langword="null"/>, the default resolver reads dictionaries or <see cref="System.Text.Json.JsonElement"/> objects by field name.
    /// Only cancellation of the request's <see cref="System.Threading.CancellationToken"/> aborts the request; all other exceptions become execution errors.
    /// </param>
    /// <param name="arguments">Optional field argument definitions.</param>
    public ObjectTypeBuilder Field(
        string name,
        IGraphQLType type,
        Func<IResolveFieldContext, ValueTask<object?>>? resolver = null,
        params ArgumentDefinition[] arguments)
    {
        _type.AddField(new FieldDefinition(name, type, resolver, arguments));
        return this;
    }

    /// <summary>
    /// Adds a synchronous field to the object type.
    /// </summary>
    /// <param name="name">The GraphQL field name.</param>
    /// <param name="type">The field's GraphQL output type.</param>
    /// <param name="resolver">
    /// Synchronous resolver returning a scalar, list, object, or union value.
    /// Only cancellation of the request's <see cref="System.Threading.CancellationToken"/> aborts the request; all other exceptions become execution errors.
    /// </param>
    /// <param name="arguments">Optional field argument definitions.</param>
    public ObjectTypeBuilder Field(
        string name,
        IGraphQLType type,
        Func<IResolveFieldContext, object?> resolver,
        params ArgumentDefinition[] arguments)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return Field(name, type, ctx => ValueTask.FromResult(resolver(ctx)), arguments);
    }
}

public sealed class SchemaBuilder
{
    private ObjectType? _query;
    private ObjectType? _mutation;

    public static SchemaBuilder Create() => new();

    public ObjectType Object(string name, Action<ObjectTypeBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ObjectType type = new(name);
        configure(new ObjectTypeBuilder(type));
        return type;
    }

    public UnionType Union(string name, Func<object, ObjectType?> resolveType, params ObjectType[] members)
    {
        ArgumentNullException.ThrowIfNull(members);
        UnionType union = new(name, resolveType);
        foreach (ObjectType member in members)
        {
            union.AddPossibleType(member);
        }

        return union;
    }

    public SchemaBuilder Query(ObjectType query)
    {
        ArgumentNullException.ThrowIfNull(query);
        _query = query;
        return this;
    }

    public SchemaBuilder Query(string name, Action<ObjectTypeBuilder> configure) => Query(Object(name, configure));

    public SchemaBuilder Mutation(ObjectType mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        _mutation = mutation;
        return this;
    }

    public SchemaBuilder Mutation(string name, Action<ObjectTypeBuilder> configure) =>
        Mutation(Object(name, configure));

    public Schema Build()
    {
        if (_query is null)
        {
            throw new InvalidOperationException("Schema requires a Query root type.");
        }

        return new Schema(_query, _mutation);
    }
}
