using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Raun.Generator.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Raun.Generator.Lowering;

/// <summary>A step output an argument reads: the local, and the identifier that reads it.</summary>
internal readonly record struct StepOutputRead(ILocalSymbol Local, IdentifierNameSyntax Node);

/// <summary>
/// Why part of an argument cannot be lowered: the offending node, what it is (as written), and the
/// reason — reported as RAUN007.
/// </summary>
internal readonly record struct ArgumentViolation(SyntaxNode Node, string Subject, string Reason);

/// <summary>An argument re-hosted into the generated step body, with everything the lowering saw.</summary>
internal sealed record LoweredArgument<TNode>(
    TNode Node,
    IReadOnlyList<StepOutputRead> Reads,
    IReadOnlyList<ArgumentViolation> Violations)
    where TNode : SyntaxNode;

/// <summary>A DSL call's value and type arguments, lowered.</summary>
internal sealed record LoweredCall(
    IReadOnlyList<LoweredArgument<ArgumentSyntax>> Arguments,
    LoweredArgument<TypeArgumentListSyntax>? TypeArguments)
{
    public IEnumerable<ArgumentViolation> Violations
        => Arguments.SelectMany(a => a.Violations).Concat(TypeArguments?.Violations ?? []);

    public IEnumerable<StepOutputRead> Reads => Arguments.SelectMany(a => a.Reads);
}

/// <summary>
/// The one definition of what a step argument may contain, and how it is re-hosted.
/// </summary>
/// <remarks>
/// <para>
/// An argument is an ordinary C# expression, evaluated inside the consuming step when that step
/// starts. It moves from the scenario method into a static lambda in <c>Raun.Generated</c>, so every
/// name in it must mean there what it meant in the scenario:
/// </para>
/// <list type="bullet">
/// <item>a step output becomes the producing step's recorded result — a read, never a re-run;</item>
/// <item>a type, namespace, or static member named by a simple name is emitted fully qualified, so
/// the scenario's own class and namespace need not be in scope;</item>
/// <item>an extension member is called as the static method it is, on the class the scenario bound it
/// to, so that what else is in scope cannot change which one runs;</item>
/// <item><c>nameof(x)</c> becomes the string it always was.</item>
/// </list>
/// <para>
/// What cannot move, or would hide scenario structure, is a violation: a scenario local no step
/// produced, a scenario parameter, an instance member, a private member, an <c>await</c>, a step
/// call, or a write to a step output.
/// </para>
/// <para>
/// The parser runs it for every call it lowers and reports its violations as RAUN007; RAUN013's
/// parallel-access check reads the same pass's reads. Binding is by
/// symbol throughout: a lambda parameter that shadows a step local is not a read of it, and an
/// object-initializer member that shares a local's name is not rewritten.
/// </para>
/// </remarks>
internal sealed partial class ArgumentLowering : CSharpSyntaxRewriter
{
    private const string NotAStepOutput =
        "it is a local no step produced; only a step's result can flow into a later step, so produce the value with a step or compute it inside one";

    private const string ScenarioParameter =
        "it is a parameter of the scenario method, which is never called: its body is lowered into a graph, not executed";

    private const string LocalFunction =
        "it is a local function of the scenario body, which is lowered, not executed; make it a static method";

    private const string InstanceMember =
        "it is an instance member, and the step runs in static generated code; make it static";

    private const string Unreachable =
        "it is not visible outside its type or file, and the step runs in generated code; make it internal";

    private const string Await =
        "an argument is evaluated when its step starts and cannot await; do the asynchronous work inside a step";

    private const string NestedStep =
        "a step cannot run inside another step's argument; await it as its own statement and pass its result";

    private const string WritesBoundValue =
        "an argument must not change a step's result or scenario case argument, which later steps read too";

    private readonly SemanticModel _model;
    private readonly SyntaxNode _root;
    private readonly Func<ISymbol, ExpressionSyntax?> _stepValue;
    private readonly bool _preserveStepValueTypes;
    private readonly List<StepOutputRead> _reads = [];
    private readonly List<ArgumentViolation> _violations = [];

    private ArgumentLowering(SemanticModel model, SyntaxNode root, Func<ISymbol, ExpressionSyntax?> stepValue, bool preserveStepValueTypes)
    {
        _model = model;
        _root = root;
        _stepValue = stepValue;
        _preserveStepValueTypes = preserveStepValueTypes;
    }

    /// <summary>
    /// Lowers every argument of a DSL call, and its explicit type arguments.
    /// </summary>
    public static LoweredCall LowerCall(
        SemanticModel model, InvocationExpressionSyntax call, Func<ISymbol, ExpressionSyntax?> stepValue)
        => new(
            call.ArgumentList.Arguments.Select(argument => Lower(model, argument, stepValue)).ToList(),
            call.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax generic }
                ? Lower(model, generic.TypeArgumentList, stepValue)
                : null);

    /// <summary>
    /// Lowers <paramref name="node"/>, which must be part of <paramref name="model"/>'s tree.
    /// <paramref name="stepValue"/> spells a scenario-level symbol that carries a step's value — a
    /// step-output local, or a LINQ unroll's loop variable — and returns null for anything else.
    /// </summary>
    public static LoweredArgument<TNode> Lower<TNode>(
        SemanticModel model, TNode node, Func<ISymbol, ExpressionSyntax?> stepValue, bool preserveStepValueTypes = false)
        where TNode : SyntaxNode
    {
        var lowering = new ArgumentLowering(model, node, stepValue, preserveStepValueTypes);
        var lowered = (TNode)lowering.Visit(node);
        return new LoweredArgument<TNode>(lowered, lowering._reads, lowering._violations);
    }

    public override SyntaxNode? VisitInterpolation(InterpolationSyntax node)
    {
        var lowered = (InterpolationSyntax)base.VisitInterpolation(node)!;
        // An alias qualifier's ':' can be parsed as an interpolation format delimiter.
        return lowered.Expression.DescendantNodesAndSelf().OfType<AliasQualifiedNameSyntax>().Any()
            ? lowered.WithExpression(ParenthesizedExpression(lowered.Expression))
            : lowered;
    }

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) => Rehost(node, node);

    public override SyntaxNode? VisitGenericName(GenericNameSyntax node)
        => Rehost(node, (GenericNameSyntax)base.VisitGenericName(node)!);

    /// <summary>
    /// Re-hosts one simple name. <paramref name="name"/> is the node with its own type arguments
    /// already lowered (the node itself, for an identifier).
    /// </summary>
    private SyntaxNode Rehost(SimpleNameSyntax node, SimpleNameSyntax name)
    {
        if (node.IsVar || _model.GetSymbolInfo(node).Symbol is not { } symbol || DeclaredWithin(symbol))
        {
            return name;
        }

        // Bound by its context (after a `.`, an initializer's member, a label): nothing to rewrite, but
        // a private member reached through a qualifier is as unreachable as one named directly.
        if (IsBoundByContext(node))
        {
            return IsTypeOrMember(symbol) && !SymbolHelpers.IsReachable(symbol) && !IsInUnreachableType(node) ? Violate(node, Unreachable) : name;
        }

        if (_stepValue(symbol) is { } value)
        {
            if (symbol is ILocalSymbol local && node is IdentifierNameSyntax identifier)
            {
                _reads.Add(new StepOutputRead(local, identifier));
                if (local.Type is { IsValueType: true, IsReadOnly: false } && MutatesCopy(identifier))
                {
                    return Violate(identifier, "a step output is read by value; use a readonly struct member or return the updated value from a step");
                }
            }

            // Note handlers capture the authored declared type, not the producer's result type.
            // Keep this opt-in so unrelated DSL argument/interpolation lowering stays unchanged.
            var declaredType = symbol switch
            {
                ILocalSymbol declaredLocal => declaredLocal.Type,
                IParameterSymbol parameter => parameter.Type,
                _ => null,
            };
            if (_preserveStepValueTypes && declaredType is not null)
            {
                value = ParenthesizedExpression(CastExpression(TypeSyntaxFactory.From(declaredType), ParenthesizedExpression(value)));
            }

            return value.WithTriviaFrom(node);
        }

        return symbol switch
        {
            ILocalSymbol => Violate(node, NotAStepOutput),
            IParameterSymbol => Violate(node, ScenarioParameter),
            IMethodSymbol { MethodKind: MethodKind.LocalFunction } => Violate(node, LocalFunction),
            INamespaceSymbol ns => TypeSyntaxFactory.GlobalNamespaceName(ns).WithTriviaFrom(node),
            ITypeSymbol type => SymbolHelpers.IsReachable(type)
                ? (name is GenericNameSyntax && type is INamedTypeSymbol named
                    ? TypeSyntaxFactory.Qualify(named, name.WithoutTrivia())
                    : TypeSyntaxFactory.From(type)).WithTriviaFrom(node)
                : Violate(node, Unreachable),
            _ when IsTypeOrMember(symbol) => QualifyMember(node, symbol, name),
            _ => name,
        };
    }

    /// <summary>True for a member written after the name of a type that is itself out of reach, which
    /// is reported where the type is named.</summary>
    private bool IsInUnreachableType(SimpleNameSyntax member)
    {
        var qualifier = member.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Expression,
            QualifiedNameSyntax qualified => qualified.Left,
            _ => null,
        };
        return qualifier is not null
            && _model.GetSymbolInfo(qualifier).Symbol is ITypeSymbol type
            && !SymbolHelpers.IsReachable(type);
    }

    private static bool IsTypeOrMember(ISymbol symbol)
        => symbol is ITypeSymbol or IFieldSymbol or IPropertySymbol or IMethodSymbol or IEventSymbol;

    public override SyntaxNode? VisitThisExpression(ThisExpressionSyntax node) => Violate(node, InstanceMember);

    public override SyntaxNode? VisitBaseExpression(BaseExpressionSyntax node) => Violate(node, InstanceMember);

    /// <summary>An <c>await</c> evaluated with the argument is refused; one inside a lambda or local
    /// function the argument declares runs whenever that callback runs, and is the callback's business.</summary>
    public override SyntaxNode? VisitAwaitExpression(AwaitExpressionSyntax node)
        => node.Ancestors().TakeWhile(ancestor => ancestor != _root)
            .Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                ? base.VisitAwaitExpression(node)
                : Violate(node, "await", Await);

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        // nameof reads nothing at run time; its value is the name as written.
        if (_model.GetOperation(node) is INameOfOperation { ConstantValue: { HasValue: true, Value: string name } })
        {
            return LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(name)).WithTriviaFrom(node);
        }

        if (node.Expression is MemberAccessExpressionSyntax member
            && _model.GetSymbolInfo(node).Symbol is IMethodSymbol { IsStatic: false } method
            && SymbolHelpers.WorldOfStepClass(method.ContainingType) is not null)
        {
            return Violate(node, member.ToString(), NestedStep);
        }

        if (ExtensionCall(node) is { } call)
        {
            return call;
        }

        var lowered = (InvocationExpressionSyntax)base.VisitInvocationExpression(node)!;
        return CallerInfo.Arguments(_model, node) is { Count: > 0 } callerInfo
            ? lowered.AddArgumentListArguments([.. callerInfo])
            : lowered;
    }

    public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
    {
        var lowered = (ObjectCreationExpressionSyntax)base.VisitObjectCreationExpression(node)!;
        return CallerInfo.Arguments(_model, node) is { Count: > 0 } callerInfo
            ? lowered.WithArgumentList((lowered.ArgumentList ?? ArgumentList()).AddArguments([.. callerInfo]))
            : lowered;
    }

    public override SyntaxNode? VisitAssignmentExpression(AssignmentExpressionSyntax node)
    {
        if (IsBoundValue(node.Left))
        {
            Violate(node.Left, WritesBoundValue);
        }

        return base.VisitAssignmentExpression(node);
    }

    public override SyntaxNode? VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node)
    {
        if (node.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression
            && IsBoundValue(node.Operand))
        {
            Violate(node.Operand, WritesBoundValue);
        }

        return base.VisitPrefixUnaryExpression(node);
    }

    public override SyntaxNode? VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node)
    {
        if (node.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression
            && IsBoundValue(node.Operand))
        {
            Violate(node.Operand, WritesBoundValue);
        }

        return base.VisitPostfixUnaryExpression(node);
    }

    // Writable struct fields share their receiver's storage. A reference, a
    // by-value property or an array element breaks that chain.
    private bool MutatesCopy(ExpressionSyntax receiver)
    {
        while (true)
        {
            switch (receiver.Parent)
            {
                case ParenthesizedExpressionSyntax parentheses:
                    receiver = parentheses;
                    continue;
                case PostfixUnaryExpressionSyntax suppressed when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    receiver = suppressed;
                    continue;
                case MemberAccessExpressionSyntax access when access.Expression == receiver:
                    var member = _model.GetSymbolInfo(access).Symbol;
                    if (member is IFieldSymbol { IsReadOnly: false, Type: { IsValueType: true, IsReadOnly: false } })
                    {
                        receiver = access;
                        continue;
                    }

                    return member is IPropertySymbol { GetMethod.IsReadOnly: false }
                        || (access.Parent is InvocationExpressionSyntax { Expression: var called } && called == access
                            && member is IMethodSymbol { IsReadOnly: false, IsStatic: false, ReducedFrom: null, ContainingType.IsValueType: true });
                case ElementAccessExpressionSyntax element when element.Expression == receiver:
                    return _model.GetSymbolInfo(element).Symbol is IPropertySymbol { GetMethod.IsReadOnly: false };
                default:
                    return false;
            }
        }
    }

    public override SyntaxNode? VisitArgument(ArgumentSyntax node)
    {
        if (node.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword
            && IsBoundValue(node.Expression))
        {
            Violate(node.Expression, WritesBoundValue);
        }

        return base.VisitArgument(node);
    }

    /// <summary><c>new { customer }</c> takes its member name from the identifier; once the identifier
    /// is rewritten into something else, the name has to be spelled out.</summary>
    public override SyntaxNode? VisitAnonymousObjectMemberDeclarator(AnonymousObjectMemberDeclaratorSyntax node)
    {
        if (node.NameEquals is not null || node.Expression is not IdentifierNameSyntax name)
        {
            return base.VisitAnonymousObjectMemberDeclarator(node);
        }

        var expression = (ExpressionSyntax)Visit(name)!;
        return expression is IdentifierNameSyntax
            ? node.WithExpression(expression)
            : node.WithNameEquals(NameEquals(IdentifierName(name.Identifier.WithoutTrivia())))
                .WithExpression(expression.WithoutLeadingTrivia())
                .WithLeadingTrivia(name.GetLeadingTrivia());
    }

    /// <summary>
    /// A simple name whose meaning comes from the syntax around it rather than from scope: a member
    /// after <c>.</c> or <c>?.</c>, the right side of a qualified name, an argument or tuple label, an
    /// anonymous-object or pattern member name, or the member an object/<c>with</c> initializer
    /// assigns. It moves with its context and needs no rewriting.
    /// </summary>
    private static bool IsBoundByContext(SimpleNameSyntax node)
        => node.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Expression == node => IsPatternMemberPath(access),
            MemberAccessExpressionSyntax access => access.Name == node,
            QualifiedNameSyntax qualified => qualified.Right == node,
            MemberBindingExpressionSyntax or AliasQualifiedNameSyntax => true,
            NameColonSyntax or NameEqualsSyntax or ExpressionColonSyntax => true,
            AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax initializer } assignment
                => assignment.Left == node
                    && initializer.Kind() is SyntaxKind.ObjectInitializerExpression or SyntaxKind.WithInitializerExpression,
            _ => false,
        };

    /// <summary>True when <paramref name="access"/> heads an extended property pattern's member path
    /// (<c>{ Customer.Name: … }</c>): its leftmost name is a member of the pattern's input, not a name
    /// in scope.</summary>
    private static bool IsPatternMemberPath(MemberAccessExpressionSyntax access)
    {
        SyntaxNode top = access;
        while (top.Parent is MemberAccessExpressionSyntax outer && outer.Expression == top)
        {
            top = outer;
        }

        return top.Parent is ExpressionColonSyntax;
    }

    /// <summary>True for a symbol the argument declares itself — a lambda parameter, a pattern or
    /// <c>out</c> variable, a lambda's local, a local function and its type parameters — which lives
    /// and dies inside the lowered expression.</summary>
    private bool DeclaredWithin(ISymbol symbol)
        => symbol is ILocalSymbol or IParameterSymbol or ITypeParameterSymbol or IRangeVariableSymbol
                or IMethodSymbol { MethodKind: MethodKind.LocalFunction }
            && symbol.OriginalDefinition.DeclaringSyntaxReferences.Any(
                r => r.SyntaxTree == _root.SyntaxTree && _root.Span.Contains(r.Span));

    /// <summary>True when <paramref name="target"/> is rooted in a step output or bound case argument — the value itself, or a
    /// member or element reached through it.</summary>
    private bool IsBoundValue(ExpressionSyntax target)
    {
        while (true)
        {
            switch (target)
            {
                case MemberAccessExpressionSyntax access:
                    target = access.Expression;
                    continue;
                case ElementAccessExpressionSyntax element:
                    target = element.Expression;
                    continue;
                case ParenthesizedExpressionSyntax parenthesized:
                    target = parenthesized.Expression;
                    continue;
                case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppressed:
                    target = suppressed.Operand;
                    continue;
                case IdentifierNameSyntax identifier:
                    var symbol = _model.GetSymbolInfo(identifier).Symbol;
                    return symbol is ILocalSymbol or IParameterSymbol
                        && !DeclaredWithin(symbol)
                        && _stepValue(symbol) is not null;
                default:
                    return false;
            }
        }
    }

    /// <summary>A member named by a simple name: <c>Type.Member</c> for a visible static member; a
    /// violation for an instance member (the scenario's implicit <c>this</c>) or a private one.</summary>
    private SyntaxNode QualifyMember(SimpleNameSyntax node, ISymbol member, SimpleNameSyntax name)
    {
        if (!member.IsStatic)
        {
            return Violate(node, InstanceMember);
        }

        if (!SymbolHelpers.IsReachable(member))
        {
            return Violate(node, Unreachable);
        }

        return MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                TypeSyntaxFactory.From(member.ContainingType),
                name.WithoutTrivia())
            .WithTriviaFrom(node);
    }

    private SyntaxNode Violate(SyntaxNode node, string reason) => Violate(node, node.ToString(), reason);

    private SyntaxNode Violate(SyntaxNode node, string subject, string reason)
    {
        _violations.Add(new ArgumentViolation(node, subject, reason));
        return node;
    }
}
