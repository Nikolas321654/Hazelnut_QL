using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;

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
        new KnownTypeNamesRule(),
        new LeafFieldSelectionsRule(),
        new VariablesRule(),
        new ValuesOfCorrectTypeRule(),
        new OverlappingFieldsCanBeMergedRule()
    ];

    public IReadOnlyList<GraphQLError> Validate(Schema.Schema schema, DocumentNode document)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(document);

        ValidationContext context = new(schema, document);

        if (!document.Definitions.OfType<OperationDefinitionNode>().Any())
        {
            context.ReportError("Document must contain at least one operation.", document.Location);
            return context.Errors;
        }

        foreach (IValidationRule rule in _rules)
        {
            rule.Validate(context);
        }

        return context.Errors;
    }
}
