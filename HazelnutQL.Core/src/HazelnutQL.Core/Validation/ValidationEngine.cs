using HazelnutQL.Core.Execution;
using HazelnutQL.Core.AST;

namespace HazelnutQL.Core.Validation;

public class ValidationEngine
{
    private readonly IReadOnlyList<IValidationRule> _rules;

    public ValidationEngine(IEnumerable<IValidationRule>? rules = null)
    {
        _rules = rules?.ToList() ?? DefaultRules();
    }

    public static IReadOnlyList<IValidationRule> DefaultRules() =>
    [
        new NoFragmentCyclesRule(),
        new KnownTypeNamesRule(),
        new LeafFieldSelectionsRule(),
        new VariablesRule()
    ];

    public IReadOnlyList<GraphQLError> Validate(Schema.Schema schema, DocumentNode document)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(document);

        var context = new ValidationContext(schema, document);

        if (!document.Definitions.OfType<OperationDefinitionNode>().Any())
        {
            context.ReportError("Document must contain at least one operation.", document.Location);
            return context.Errors;
        }

        foreach (var rule in _rules)
        {
            rule.Validate(context);
        }

        return context.Errors;
    }
}
