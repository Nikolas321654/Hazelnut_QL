using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;
using HazelnutQL.Core.Validation.Interfaces;

namespace HazelnutQL.Core.Validation;

public enum DirectiveLocation
{
    Query,
    Mutation,
    Field,
    FragmentDefinition,
    FragmentSpread,
    InlineFragment,
    VariableDefinition
}

public class ValidationContext
{
    private readonly List<GraphQLError> _errors = [];
    private readonly List<IGraphQLType?> _typeStack = [];
    private readonly List<FieldDefinition?> _fieldStack = [];
    private readonly HashSet<SourceLocation> _reportedDepthLocations = [];

    public ValidationContext(Schema schema, DocumentNode document, ExecutionLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(document);
        Schema = schema;
        Document = document;
        Limits = limits ?? ExecutionLimits.Default;

        Dictionary<string, FragmentDefinitionNode> fragments = new(StringComparer.Ordinal);

        foreach (IDefinitionNode def in document.Definitions)
        {
            if (def is FragmentDefinitionNode frag)
            {
                if (!fragments.TryAdd(frag.Name, frag))
                {
                    ReportError($"Duplicate fragment definition '{frag.Name}'.", frag.Location);
                }
            }
        }

        Fragments = fragments;
    }

    public Schema Schema { get; }

    public DocumentNode Document { get; }

    public ExecutionLimits Limits { get; }

    internal int MaxDepth => Limits.MaxExpandedDepth;

    internal bool ShouldAbortValidation { get; private set; }

    internal int LastValidationWorkCount { get; set; }

    public IReadOnlyDictionary<string, FragmentDefinitionNode> Fragments { get; }

    public IReadOnlyList<GraphQLError> Errors => _errors;

    public IGraphQLType? CurrentType => _typeStack.Count > 0 ? _typeStack[^1] : null;

    public IGraphQLType? ParentType => _typeStack.Count >= 2 ? _typeStack[^2] : null;

    public FieldDefinition? CurrentField => _fieldStack.Count > 0 ? _fieldStack[^1] : null;

    public DirectiveLocation? CurrentDirectiveLocation { get; private set; }

    public void ReportError(string message, SourceLocation location)
    {
        _errors.Add(new GraphQLError(message, [location]));
    }

    public static IGraphQLType? Unwrap(IGraphQLType? type) =>
        type is null ? null : Schema.Unwrap(type);

    internal void AbortValidation() => ShouldAbortValidation = true;

    public IGraphQLType? ResolveTypeNode(TypeNode typeNode)
    {
        ArgumentNullException.ThrowIfNull(typeNode);
        return Schema.ResolveType(typeNode, Limits.MaxTypeDepth);
    }

    public void Walk(IASTVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        foreach (IDefinitionNode definition in Document.Definitions)
        {
            switch (definition)
            {
                case OperationDefinitionNode op:
                    WalkOperation(op, visitor, 0);
                    break;
                case FragmentDefinitionNode frag:
                    WalkFragmentDefinition(frag, visitor, 0);
                    break;
            }
        }
    }

    private void WalkOperation(OperationDefinitionNode op, IASTVisitor visitor, int depth)
    {
        if (!CheckDepth(depth, op.Location))
        {
            return;
        }

        ObjectType? rootType = op.Operation == OperationType.Query ? Schema.Query : Schema.Mutation;
        _typeStack.Add(rootType);
        visitor.EnterOperation(op, this);

        foreach (VariableDefinitionNode varDef in op.VariableDefinitions)
        {
            visitor.EnterVariableDefinition(varDef, this);
            WalkDirectives(varDef.Directives, DirectiveLocation.VariableDefinition, visitor);
        }

        DirectiveLocation opLocation = op.Operation == OperationType.Query
            ? DirectiveLocation.Query
            : DirectiveLocation.Mutation;
        WalkDirectives(op.Directives, opLocation, visitor);

        WalkSelectionSet(op.SelectionSet, visitor, depth + 1);

        visitor.LeaveOperation(op, this);
        _typeStack.RemoveAt(_typeStack.Count - 1);
    }

    private void WalkFragmentDefinition(FragmentDefinitionNode frag, IASTVisitor visitor, int depth)
    {
        if (!CheckDepth(depth, frag.Location))
        {
            return;
        }

        IGraphQLType? fragType = Schema.GetType(frag.TypeCondition.Name);
        _typeStack.Add(fragType);
        visitor.EnterFragmentDefinition(frag, this);

        WalkDirectives(frag.Directives, DirectiveLocation.FragmentDefinition, visitor);

        WalkSelectionSet(frag.SelectionSet, visitor, depth + 1);

        visitor.LeaveFragmentDefinition(frag, this);
        _typeStack.RemoveAt(_typeStack.Count - 1);
    }

    private void WalkSelectionSet(SelectionSetNode selectionSet, IASTVisitor visitor, int depth)
    {
        if (!CheckDepth(depth, selectionSet.Location))
        {
            return;
        }

        foreach (ISelectionNode selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    WalkField(field, visitor, depth + 1);
                    break;
                case FragmentSpreadNode spread:
                    visitor.EnterFragmentSpread(spread, this);
                    WalkDirectives(spread.Directives, DirectiveLocation.FragmentSpread, visitor);
                    break;
                case InlineFragmentNode inline:
                    WalkInlineFragment(inline, visitor, depth + 1);
                    break;
            }
        }
    }

    private void WalkField(FieldNode field, IASTVisitor visitor, int depth)
    {
        if (!CheckDepth(depth, field.Location))
        {
            return;
        }

        IGraphQLType? parentNamed = Unwrap(CurrentType);
        FieldDefinition? fieldDef = null;

        if (parentNamed is ObjectType obj)
        {
            obj.Fields.TryGetValue(field.Name, out fieldDef);
        }

        _fieldStack.Add(fieldDef);
        _typeStack.Add(fieldDef?.Type);

        visitor.EnterField(field, this);

        foreach (ArgumentNode arg in field.Arguments)
        {
            visitor.EnterArgument(arg, this);
        }

        WalkDirectives(field.Directives, DirectiveLocation.Field, visitor);

        if (field.SelectionSet is not null)
        {
            WalkSelectionSet(field.SelectionSet, visitor, depth + 1);
        }

        visitor.LeaveField(field, this);
        _typeStack.RemoveAt(_typeStack.Count - 1);
        _fieldStack.RemoveAt(_fieldStack.Count - 1);
    }

    private void WalkInlineFragment(InlineFragmentNode inline, IASTVisitor visitor, int depth)
    {
        if (!CheckDepth(depth, inline.Location))
        {
            return;
        }

        IGraphQLType? nextType = inline.TypeCondition is not null
            ? Schema.GetType(inline.TypeCondition.Name)
            : CurrentType;

        _typeStack.Add(nextType);
        visitor.EnterInlineFragment(inline, this);

        WalkDirectives(inline.Directives, DirectiveLocation.InlineFragment, visitor);

        WalkSelectionSet(inline.SelectionSet, visitor, depth + 1);

        visitor.LeaveInlineFragment(inline, this);
        _typeStack.RemoveAt(_typeStack.Count - 1);
    }

    private void WalkDirectives(
        IReadOnlyList<DirectiveNode> directives,
        DirectiveLocation location,
        IASTVisitor visitor)
    {
        if (directives.Count == 0)
        {
            return;
        }

        DirectiveLocation? previous = CurrentDirectiveLocation;
        CurrentDirectiveLocation = location;
        try
        {
            foreach (DirectiveNode directive in directives)
            {
                WalkDirective(directive, visitor);
            }
        }
        finally
        {
            CurrentDirectiveLocation = previous;
        }
    }

    private void WalkDirective(DirectiveNode directive, IASTVisitor visitor)
    {
        visitor.EnterDirective(directive, this);
        foreach (ArgumentNode arg in directive.Arguments)
        {
            visitor.EnterArgument(arg, this);
        }
    }

    private bool CheckDepth(int depth, SourceLocation location)
    {
        if (depth <= Limits.MaxExpandedDepth)
        {
            return true;
        }

        if (_reportedDepthLocations.Add(location))
        {
            ReportError($"Query exceeds maximum validation nesting depth of {Limits.MaxExpandedDepth}.", location);
        }

        AbortValidation();
        return false;
    }
}
