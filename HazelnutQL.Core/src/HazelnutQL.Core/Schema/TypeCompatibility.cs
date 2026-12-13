using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

internal static class TypeCompatibility
{
    public static bool DoTypesOverlap(IGraphQLType? typeA, IGraphQLType? typeB)
    {
        IGraphQLType? namedA = typeA is null ? null : Schema.Unwrap(typeA);
        IGraphQLType? namedB = typeB is null ? null : Schema.Unwrap(typeB);

        if (namedA is null || namedB is null || ReferenceEquals(namedA, namedB))
        {
            return true;
        }

        return (namedA, namedB) switch
        {
            (UnionType union, ObjectType obj) => union.Contains(obj),
            (ObjectType obj, UnionType union) => union.Contains(obj),
            (UnionType u1, UnionType u2) => u1.PossibleTypes.Any(u2.Contains),
            _ => false
        };
    }

    public static bool DoesFragmentTypeApply(Schema schema, ObjectType runtimeType, string typeConditionName)
    {
        if (string.Equals(runtimeType.Name, typeConditionName, StringComparison.Ordinal))
        {
            return true;
        }

        return schema.GetType(typeConditionName) is UnionType union && union.Contains(runtimeType);
    }
}
