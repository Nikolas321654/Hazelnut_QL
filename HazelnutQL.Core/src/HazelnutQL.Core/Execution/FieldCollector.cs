using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Schema;

namespace HazelnutQL.Core.Execution;

internal static class FieldCollector
{
    public const int DefaultMaxExpandedDepth = 256;

    private static readonly NonNullType NonNullBoolean = new(ScalarTypes.Boolean);

    public static Dictionary<string, List<FieldNode>> CollectFields(
        Schema.Schema schema,
        ObjectType runtimeType,
        SelectionSetNode selectionSet,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        IReadOnlyDictionary<string, object?> variables,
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
        Schema.Schema schema,
        ObjectType runtimeType,
        SelectionSetNode selectionSet,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        IReadOnlyDictionary<string, object?> variables,
        HashSet<string> visitedFragments,
        Dictionary<string, List<FieldNode>> grouped,
        int depth,
        int maxDepth)
    {
        if (depth > maxDepth)
        {
            throw new InvalidOperationException($"Query exceeds maximum expanded selection depth of {maxDepth}.");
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

    public static bool DoesFragmentTypeApply(Schema.Schema schema, ObjectType runtimeType, string typeConditionName)
    {
        if (string.Equals(runtimeType.Name, typeConditionName, StringComparison.Ordinal))
        {
            return true;
        }

        return schema.GetType(typeConditionName) is UnionType union && union.Contains(runtimeType);
    }

    public static bool ShouldIncludeNode(
        IReadOnlyList<DirectiveNode> directives,
        IReadOnlyDictionary<string, object?> variables)
    {
        foreach (DirectiveNode directive in directives)
        {
            if (directive.Name is not ("skip" or "include"))
            {
                continue;
            }

            ArgumentNode? ifArg = null;
            foreach (ArgumentNode argument in directive.Arguments)
            {
                if (argument.Name == "if")
                {
                    ifArg = argument;
                    break;
                }
            }

            if (ifArg is null)
            {
                continue;
            }

            object? conditionValue = ValueCoercer.EvaluateAstValue(
                ifArg.Value,
                NonNullBoolean,
                variables,
                $"@{directive.Name}(if:)");

            bool flag = conditionValue is true;
            if (directive.Name == "skip" && flag)
            {
                return false;
            }

            if (directive.Name == "include" && !flag)
            {
                return false;
            }
        }

        return true;
    }
}
