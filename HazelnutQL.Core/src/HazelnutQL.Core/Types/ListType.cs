using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

public class ListType : IGraphQLType
{
    public ListType(IGraphQLType elementType)
    {
        ArgumentNullException.ThrowIfNull(elementType);
        ElementType = elementType;
    }

    public IGraphQLType ElementType { get; }

    public string Name => "[" + ElementType.Name + "]";

    public override string ToString() => Name;
}
