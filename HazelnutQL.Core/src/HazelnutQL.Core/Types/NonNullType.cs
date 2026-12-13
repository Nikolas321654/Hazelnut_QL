using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

public class NonNullType : IGraphQLType
{
    public NonNullType(IGraphQLType innerType)
    {
        ArgumentNullException.ThrowIfNull(innerType);
        if (innerType is NonNullType)
        {
            throw new ArgumentException("NonNullType cannot wrap another NonNullType.", nameof(innerType));
        }

        InnerType = innerType;
    }

    public IGraphQLType InnerType { get; }

    public string Name => InnerType.Name + "!";

    public override string ToString() => Name;
}
