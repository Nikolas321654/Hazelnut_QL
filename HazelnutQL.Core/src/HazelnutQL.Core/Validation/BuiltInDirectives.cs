using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Validation;

internal static class BuiltInDirectives
{
    public const string SkipName = "skip";
    public const string IncludeName = "include";
    public const string IfArgumentName = "if";

    public static readonly NonNullType IfArgumentType = new(ScalarTypes.Boolean);

    public static bool IsBuiltIn(string directiveName) =>
        directiveName is SkipName or IncludeName;

    public static bool IsValidLocation(string directiveName, DirectiveLocation? location) =>
        IsBuiltIn(directiveName) && location is DirectiveLocation.Field
            or DirectiveLocation.FragmentSpread
            or DirectiveLocation.InlineFragment;

    public static IGraphQLType? GetArgumentType(string directiveName, string argumentName) =>
        IsBuiltIn(directiveName) && argumentName == IfArgumentName ? IfArgumentType : null;
}
