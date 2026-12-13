using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Execution;

internal static class FieldCollector
{
    public const int DefaultMaxExpandedDepth = ExecutionLimits.DefaultMaxExpandedDepth;

    public static Dictionary<string, List<FieldNode>> CollectFields(
        Schema schema,
        ObjectType runtimeType,
        SelectionSetNode selectionSet,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        CoercedVariables variables,
        HashSet<string> visitedFragments,
        int currentDepth = 0,
        int maxDepth = DefaultMaxExpandedDepth)
    {
        Dictionary<string, List<FieldNode>> grouped = new(StringComparer.Ordinal);
        CollectFieldsRecursive(
            schema,
            runtimeType,
            selectionSet,
            fragments,
            variables,
            visitedFragments,
            grouped,
            currentDepth,
            maxDepth);
        return grouped;
    }

    private static void CollectFieldsRecursive(
        Schema schema,
        ObjectType runtimeType,
        SelectionSetNode selectionSet,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        CoercedVariables variables,
        HashSet<string> visitedFragments,
        Dictionary<string, List<FieldNode>> grouped,
        int depth,
        int maxDepth)
    {
        if (depth > maxDepth)
        {
            throw new GraphQLRequestException(
                $"Query exceeds maximum expanded selection depth of {maxDepth}.",
                selectionSet.Location);
        }

        foreach (ISelectionNode selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    if (!ShouldIncludeNode(field.Directives, variables))
                    {
                        continue;
                    }

                    if (!grouped.TryGetValue(field.ResponseKey, out List<FieldNode>? list))
                    {
                        list = [];
                        grouped[field.ResponseKey] = list;
                    }

                    list.Add(field);
                    break;

                case InlineFragmentNode inline:
                    if (!ShouldIncludeNode(inline.Directives, variables))
                    {
                        continue;
                    }

                    if (inline.TypeCondition is not null && !DoesFragmentTypeApply(schema, runtimeType, inline.TypeCondition.Name))
                    {
                        continue;
                    }

                    CollectFieldsRecursive(
                        schema,
                        runtimeType,
                        inline.SelectionSet,
                        fragments,
                        variables,
                        visitedFragments,
                        grouped,
                        depth + 1,
                        maxDepth);
                    break;

                case FragmentSpreadNode spread:
                    if (!ShouldIncludeNode(spread.Directives, variables))
                    {
                        continue;
                    }

                    if (!visitedFragments.Add(spread.Name))
                    {
                        continue;
                    }

                    if (!fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? fragment))
                    {
                        continue;
                    }

                    if (!DoesFragmentTypeApply(schema, runtimeType, fragment.TypeCondition.Name))
                    {
                        continue;
                    }

                    CollectFieldsRecursive(
                        schema,
                        runtimeType,
                        fragment.SelectionSet,
                        fragments,
                        variables,
                        visitedFragments,
                        grouped,
                        depth + 1,
                        maxDepth);
                    break;
            }
        }
    }

    public static bool DoesFragmentTypeApply(Schema schema, ObjectType runtimeType, string typeConditionName) =>
        TypeCompatibility.DoesFragmentTypeApply(schema, runtimeType, typeConditionName);

    public static bool ShouldIncludeNode(
        IReadOnlyList<DirectiveNode> directives,
        CoercedVariables variables)
    {
        foreach (DirectiveNode directive in directives)
        {
            if (!BuiltInDirectives.IsBuiltIn(directive.Name))
            {
                continue;
            }

            ArgumentNode? ifArg = null;
            foreach (ArgumentNode argument in directive.Arguments)
            {
                if (argument.Name == BuiltInDirectives.IfArgumentName)
                {
                    ifArg = argument;
                    break;
                }
            }

            if (ifArg is null)
            {
                continue;
            }

            object? conditionValue;
            try
            {
                conditionValue = ValueCoercer.EvaluateAstValue(
                    ifArg.Value,
                    BuiltInDirectives.IfArgumentType,
                    variables,
                    $"@{directive.Name}({BuiltInDirectives.IfArgumentName}:)");
            }
            catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
            {
                throw new GraphQLRequestException(ExecutionErrorHelper.NormalizeErrorMessage(ex), ifArg.Value.Location, ex);
            }

            bool flag = conditionValue is true;
            if (directive.Name == BuiltInDirectives.SkipName && flag)
            {
                return false;
            }

            if (directive.Name == BuiltInDirectives.IncludeName && !flag)
            {
                return false;
            }
        }

        return true;
    }
}
