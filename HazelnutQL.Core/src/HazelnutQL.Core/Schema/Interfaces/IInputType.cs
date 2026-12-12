namespace HazelnutQL.Core.TypeSystem.Interfaces;

public interface IInputType : IGraphQLType
{
    internal bool IsInternalInputType { get; }
}
