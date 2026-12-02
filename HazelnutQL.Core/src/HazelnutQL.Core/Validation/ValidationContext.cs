using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;
using HazelnutQL.Core.Validation.Interfaces;

namespace HazelnutQL.Core.Validation;

public class ValidationContext
{
    private const int DefaultMaxDepth = 256;

    private readonly List<GraphQLError> _errors = [];
    private readonly Stack<IGraphQLType?> _typeStack = new();
    private readonly Stack<FieldDefinition?> _fieldStack = new();
    private readonly int _maxDepth;

    public ValidationContext(Schema.Schema schema, DocumentNode document, int maxDepth = DefaultMaxDepth)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(document);
        Schema = schema;
        Document = document;
        _maxDepth = maxDepth;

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

    public Schema.Schema Schema { get; }

    public DocumentNode Document { get; }

    public IReadOnlyDictionary<string, FragmentDefinitionNode> Fragments { get; }

    public IReadOnlyList<GraphQLError> Errors => _errors;

    public IGraphQLType? CurrentType => _typeStack.Count > 0 ? _typeStack.Peek() : null;

    public IGraphQLType? ParentType
    {
        get
        {
            if (_typeStack.Count < 2)
            {
                return null;
            }

            IGraphQLType? top = _typeStack.Pop();
            IGraphQLType? parent = _typeStack.Peek();
            _typeStack.Push(top);

            return parent;
        }
    }

    public FieldDefinition? CurrentField => _fieldStack.Count > 0 ? _fieldStack.Peek() : null;

    public void ReportError(string message, SourceLocation location)
    {
        _errors.Add(new GraphQLError(message, [location]));
    }

    public static IGraphQLType? Unwrap(IGraphQLType? type)
    {
        while (type is NonNullType or ListType)
        {
            type = type switch
            {
                NonNullType nn => nn.InnerType,
                ListType list => list.ElementType,
                _ => type
            };
        }

        return type;
    }

    public IGraphQLType? ResolveTypeNode(TypeNode typeNode) => ValueCoercer.ResolveTypeNode(Schema, typeNode);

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
        _typeStack.Push(rootType);
        visitor.EnterOperation(op, this);

        foreach (VariableDefinitionNode varDef in op.VariableDefinitions)
        {
            visitor.EnterVariableDefinition(varDef, this);
        }

        foreach (DirectiveNode directive in op.Directives)
        {
            WalkDirective(directive, visitor);
        }

        WalkSelectionSet(op.SelectionSet, visitor, depth + 1);

        visitor.LeaveOperation(op, this);
        _typeStack.Pop();
    }

    private void WalkFragmentDefinition(FragmentDefinitionNode frag, IASTVisitor visitor, int depth)
    {
        if (!CheckDepth(depth, frag.Location))
        {
            return;
        }

        IGraphQLType? fragType = Schema.GetType(frag.TypeCondition.Name);
        _typeStack.Push(fragType);
        visitor.EnterFragmentDefinition(frag, this);

        foreach (DirectiveNode directive in frag.Directives)
        {
            WalkDirective(directive, visitor);
        }

        WalkSelectionSet(frag.SelectionSet, visitor, depth + 1);

        visitor.LeaveFragmentDefinition(frag, this);
        _typeStack.Pop();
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
                    foreach (DirectiveNode directive in spread.Directives)
                    {
                        WalkDirective(directive, visitor);
                    }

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

        _fieldStack.Push(fieldDef);
        _typeStack.Push(fieldDef?.Type);

        visitor.EnterField(field, this);

        foreach (ArgumentNode arg in field.Arguments)
        {
            visitor.EnterArgument(arg, this);
        }

        foreach (DirectiveNode directive in field.Directives)
        {
            WalkDirective(directive, visitor);
        }

        if (field.SelectionSet is not null)
        {
            WalkSelectionSet(field.SelectionSet, visitor, depth + 1);
        }

        visitor.LeaveField(field, this);
        _typeStack.Pop();
        _fieldStack.Pop();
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

        _typeStack.Push(nextType);
        visitor.EnterInlineFragment(inline, this);

        foreach (DirectiveNode directive in inline.Directives)
        {
            WalkDirective(directive, visitor);
        }

        WalkSelectionSet(inline.SelectionSet, visitor, depth + 1);

        visitor.LeaveInlineFragment(inline, this);
        _typeStack.Pop();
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
        if (depth <= _maxDepth)
        {
            return true;
        }

        ReportError($"Query exceeds maximum validation nesting depth of {_maxDepth}.", location);
        return false;
    }
}
