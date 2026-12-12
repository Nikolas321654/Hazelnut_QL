using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.TypeSystem;

namespace HazelnutQL.Core.Validation;

public class ValidationEngine
{
    internal static readonly ValidationEngine Default = new();

    private readonly IReadOnlyList<IValidationRule> _rules;

    public ValidationEngine(IEnumerable<IValidationRule>? rules = null)
    {
        _rules = rules?.ToList() ?? DefaultRules();
    }

    public static IReadOnlyList<IValidationRule> DefaultRules() =>
    [
        new OperationDefinitionsRule(),
        new NoFragmentCyclesRule(),
        new NoUnusedFragmentsRule(),
        new KnownTypeNamesRule(),
        new LeafFieldSelectionsRule(),
        new VariablesRule(),
        new ValuesOfCorrectTypeRule(),
        new OverlappingFieldsCanBeMergedRule()
    ];

    public IReadOnlyList<GraphQLError> Validate(
        Schema schema,
        DocumentNode document,
        ExecutionLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(document);

        ValidationContext context = new(schema, document, limits);

        if (!document.Definitions.OfType<OperationDefinitionNode>().Any())
        {
            context.ReportError("Document must contain at least one operation.", document.Location);
            return context.Errors;
        }

        foreach (IValidationRule rule in _rules)
        {
            if (rule is OperationDefinitionsRule or NoFragmentCyclesRule)
            {
                rule.Validate(context);
            }
        }

        if (!ExpandedDepthValidator.Validate(context) || context.ShouldAbortValidation)
        {
            return context.Errors;
        }

        foreach (IValidationRule rule in _rules)
        {
            if (rule is OperationDefinitionsRule or NoFragmentCyclesRule)
            {
                continue;
            }

            rule.Validate(context);
            if (context.ShouldAbortValidation)
            {
                break;
            }
        }

        return context.Errors;
    }
}
