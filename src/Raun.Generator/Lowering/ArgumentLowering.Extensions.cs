using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Raun.Generator.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Raun.Generator.Lowering;

/// <content>
/// Extension members. C# finds <c>x.Count()</c> through the namespaces around the call, nearest first,
/// and the generated file has other surroundings: every namespace the scenario could see, all at one
/// level. The same text can then bind to another method, or to none. So the member the scenario bound is
/// named outright, as the static method it is: <c>global::App.Extensions.Count(x)</c>. The receiver was
/// evaluated first and still is, and type inference sees the same arguments.
/// </content>
internal sealed partial class ArgumentLowering
{
    private const string OtherOverload =
        "the generated call has to name this extension method's class, and there another method of the same name would be called instead; rename one of them";

    /// <summary>What <c>.Member</c> stands on inside each enclosing <c>a?.…</c>: the variable holding
    /// <c>a</c>, or null where the conditional access is kept as written.</summary>
    private readonly Stack<IdentifierNameSyntax?> _conditionalReceivers = new();

    /// <summary>The static method behind an extension call or an extension property's getter, or null
    /// for any other member.</summary>
    private static IMethodSymbol? ExtensionImplementation(ISymbol? member) => member switch
    {
        IMethodSymbol { MethodKind: MethodKind.ReducedExtension } reduced => reduced.GetConstructedReducedFrom(),
        IMethodSymbol { ContainingType.IsExtension: true } method => method.AssociatedExtensionImplementation,
        IPropertySymbol { ContainingType.IsExtension: true, GetMethod: { } getter } => getter.AssociatedExtensionImplementation,
        _ => null,
    };

    /// <summary><c>receiver.Member(arguments)</c> as a call of the extension method it bound to, or null
    /// when it is no extension call.</summary>
    private ExpressionSyntax? ExtensionCall(InvocationExpressionSyntax node)
    {
        if (node.Expression is not (MemberAccessExpressionSyntax or MemberBindingExpressionSyntax)
            || _model.GetSymbolInfo(node).Symbol is not IMethodSymbol method
            || ExtensionImplementation(method) is not { } implementation)
        {
            return null;
        }

        var (written, name) = node.Expression is MemberAccessExpressionSyntax member
            ? (member.Expression, member.Name)
            : (null, ((MemberBindingExpressionSyntax)node.Expression).Name);
        if (!SymbolHelpers.IsReachable(implementation))
        {
            return (ExpressionSyntax)Violate(name, Unreachable);
        }

        var called = (SimpleNameSyntax)Visit(name)!;
        var arguments = ((ArgumentListSyntax)Visit(node.ArgumentList)!).Arguments;
        if (!method.IsStatic || method.MethodKind == MethodKind.ReducedExtension)
        {
            if (Receiver(node, written, implementation) is not { } receiver)
            {
                return (ExpressionSyntax)Violate(name, OtherOverload);
            }

            arguments = arguments.Insert(0, receiver);
        }

        return InvocationExpression(StaticMember(implementation, called))
            .WithArgumentList(ArgumentList(arguments.AddRange(CallerInfo.Arguments(_model, node))))
            .WithTriviaFrom(node);
    }

    /// <summary><c>receiver.Property</c>, read, as a call of the extension property's getter.</summary>
    private InvocationExpressionSyntax? ExtensionPropertyRead(ExpressionSyntax node, ExpressionSyntax? written)
    {
        if (_model.GetSymbolInfo(node).Symbol is not IPropertySymbol property
            || ExtensionImplementation(property) is not { } getter
            || !SymbolHelpers.IsReachable(getter)
            || IsWriteTarget(node))
        {
            return null;
        }

        var arguments = property.IsStatic
            ? ArgumentList()
            : ArgumentList(SingletonSeparatedList(PassReceiver(written, getter.Parameters[0].RefKind)));
        return InvocationExpression(StaticMember(getter, IdentifierName(getter.Name)))
            .WithArgumentList(arguments)
            .WithTriviaFrom(node);
    }

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        => (SyntaxNode?)ExtensionPropertyRead(node, node.Expression) ?? base.VisitMemberAccessExpression(node);

    public override SyntaxNode? VisitMemberBindingExpression(MemberBindingExpressionSyntax node)
    {
        if (_conditionalReceivers.Peek() is not { } receiver)
        {
            return base.VisitMemberBindingExpression(node);
        }

        return (SyntaxNode?)ExtensionPropertyRead(node, written: null)
            ?? MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, receiver, (SimpleNameSyntax)Visit(node.Name)!);
    }

    public override SyntaxNode? VisitElementBindingExpression(ElementBindingExpressionSyntax node)
        => _conditionalReceivers.Peek() is { } receiver
            ? ElementAccessExpression(receiver, (BracketedArgumentListSyntax)Visit(node.ArgumentList)!)
            : base.VisitElementBindingExpression(node);

    private static MemberAccessExpressionSyntax StaticMember(IMethodSymbol method, SimpleNameSyntax name)
        => MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression, TypeSyntaxFactory.From(method.ContainingType), name.WithoutTrivia());

    /// <summary>
    /// The receiver as the static method's first argument, or null when no spelling of it calls the
    /// method the scenario bound. A static call considers more than the extension call did: methods of
    /// that name that are no extensions, and receivers that need a numeric or user-defined conversion.
    /// Where the class has such a method, the compiler is asked which one the static call binds to.
    /// </summary>
    private ArgumentSyntax? Receiver(InvocationExpressionSyntax node, ExpressionSyntax? written, IMethodSymbol implementation)
    {
        var parameter = implementation.Parameters[0];
        var passed = PassReceiver(written, parameter.RefKind);
        var standIn = written
            ?? PostfixUnaryExpression(SyntaxKind.SuppressNullableWarningExpression, DefaultExpression(TypeSyntaxFactory.From(parameter.Type)));
        if (!MayBindOtherwise(standIn, written is not null, implementation)
            || BindsTo(implementation, node, passed.WithExpression(standIn)))
        {
            return passed;
        }

        ExpressionSyntax AsParameter(ExpressionSyntax receiver)
            => CastExpression(TypeSyntaxFactory.FromAnnotated(parameter.Type), ParenthesizedExpression(receiver));
        return parameter.RefKind == RefKind.None && BindsTo(implementation, node, Argument(AsParameter(standIn)))
            ? Argument(AsParameter(passed.Expression))
            : null;
    }

    private bool MayBindOtherwise(ExpressionSyntax receiver, bool inTree, IMethodSymbol implementation)
        => implementation.ContainingType.GetMembers(implementation.Name)
            .OfType<IMethodSymbol>()
            .Where(other => !SymbolEqualityComparer.Default.Equals(other, implementation.OriginalDefinition))
            .Any(other => !other.IsExtensionMethod
                || (inTree
                    && _model.ClassifyConversion(receiver, other.Parameters[0].Type) is { IsImplicit: true } conversion
                    && conversion is { IsIdentity: false, IsReference: false, IsBoxing: false }));

    private bool BindsTo(IMethodSymbol implementation, InvocationExpressionSyntax node, ArgumentSyntax receiver)
    {
        var name = node.Expression is MemberAccessExpressionSyntax member
            ? member.Name
            : ((MemberBindingExpressionSyntax)node.Expression).Name;
        var call = InvocationExpression(StaticMember(implementation, name))
            .WithArgumentList(ArgumentList(node.ArgumentList.Arguments.Insert(0, receiver)));
        var bound = _model.GetSpeculativeSymbolInfo(node.SpanStart, call, SpeculativeBindingOption.BindAsExpression).Symbol;
        return SymbolEqualityComparer.Default.Equals(bound?.OriginalDefinition, implementation.OriginalDefinition);
    }

    private ArgumentSyntax PassReceiver(ExpressionSyntax? written, RefKind kind)
    {
        if (written is null)
        {
            // Inside a?.…: the bare .Member(…) stands on a itself.
            return Argument(_conditionalReceivers.Peek()!);
        }

        if (kind == RefKind.Ref && IsBoundValue(written))
        {
            Violate(written, WritesBoundValue);
        }

        var receiver = Argument(((ExpressionSyntax)Visit(written)!).WithoutTrivia());
        return kind switch
        {
            RefKind.Ref => receiver.WithRefKindKeyword(Token(SyntaxKind.RefKeyword)),
            RefKind.RefReadOnlyParameter when !IsBoundValue(written) && IsVariable(written)
                => receiver.WithRefKindKeyword(Token(SyntaxKind.InKeyword)),
            _ => receiver,
        };
    }

    private bool IsVariable(ExpressionSyntax expression)
        => _model.GetSymbolInfo(expression).Symbol is ILocalSymbol or IParameterSymbol or IFieldSymbol
            || expression is ElementAccessExpressionSyntax element && _model.GetTypeInfo(element.Expression).Type is IArrayTypeSymbol;

    /// <summary>
    /// <c>a?.Rest</c>. Where Rest calls an extension, there is no static spelling with <c>?.</c> in it,
    /// so it becomes what <c>?.</c> means: <c>(a is { } x ? Rest(x) : null)</c>, with <c>a</c>
    /// evaluated once and nothing of Rest evaluated when it is null.
    /// </summary>
    public override SyntaxNode? VisitConditionalAccessExpression(ConditionalAccessExpressionSyntax node)
    {
        if (!UsesExtension(node.WhenNotNull))
        {
            var receiver = (ExpressionSyntax)Visit(node.Expression)!;
            _conditionalReceivers.Push(null);
            var kept = (ExpressionSyntax)Visit(node.WhenNotNull)!;
            _conditionalReceivers.Pop();
            return node.WithExpression(receiver).WithWhenNotNull(kept);
        }

        var hasValue = HasValue(node, out var value);
        _conditionalReceivers.Push(value);
        var rest = (ExpressionSyntax)Visit(node.WhenNotNull)!;
        _conditionalReceivers.Pop();
        if (_model.GetTypeInfo(node).Type is { IsValueType: true } type)
        {
            rest = CastExpression(TypeSyntaxFactory.From(type), ParenthesizedExpression(rest));
        }

        return ParenthesizedExpression(ConditionalExpression(hasValue, rest, LiteralExpression(SyntaxKind.NullLiteralExpression)))
            .WithTriviaFrom(node);
    }

    /// <summary><c>a is { } x</c>, with a name no other conditional access of the scenario gets.</summary>
    private IsPatternExpressionSyntax HasValue(ConditionalAccessExpressionSyntax node, out IdentifierNameSyntax value)
    {
        // Counted from the scenario method, not the file: an edit above the scenario must not change
        // what is generated for it.
        var start = node.Ancestors().OfType<MemberDeclarationSyntax>().First().SpanStart;
        value = IdentifierName("__receiver" + (node.OperatorToken.SpanStart - start).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return IsPatternExpression(
            (ExpressionSyntax)Visit(node.Expression)!,
            RecursivePattern()
                .WithPropertyPatternClause(PropertyPatternClause())
                .WithDesignation(SingleVariableDesignation(value.Identifier)));
    }

    /// <summary>Whether the part after <c>?.</c> uses an extension member on its way, which is when that
    /// conditional access has to be rewritten.</summary>
    private bool UsesExtension(ExpressionSyntax? part) => part switch
    {
        InvocationExpressionSyntax call => ExtensionImplementation(_model.GetSymbolInfo(call).Symbol) is not null || UsesExtension(call.Expression),
        MemberAccessExpressionSyntax access => ReadsExtensionProperty(access) || UsesExtension(access.Expression),
        MemberBindingExpressionSyntax binding => ReadsExtensionProperty(binding),
        ElementAccessExpressionSyntax element => UsesExtension(element.Expression),
        PostfixUnaryExpressionSyntax postfix => UsesExtension(postfix.Operand),
        AssignmentExpressionSyntax assignment => UsesExtension(assignment.Left),
        ConditionalAccessExpressionSyntax conditional => UsesExtension(conditional.Expression) || UsesExtension(conditional.WhenNotNull),
        _ => false,
    };

    private bool ReadsExtensionProperty(ExpressionSyntax member)
        => _model.GetSymbolInfo(member).Symbol is IPropertySymbol property
            && ExtensionImplementation(property) is not null
            && !IsWriteTarget(member);

    private static bool IsWriteTarget(ExpressionSyntax member) => member.Parent switch
    {
        AssignmentExpressionSyntax assignment => assignment.Left == member,
        PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } => true,
        PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } => true,
        _ => false,
    };

    public override SyntaxNode? VisitExpressionStatement(ExpressionStatementSyntax node)
        => IsRewrittenConditional(node.Expression) ? ConditionalStatement(node.Expression) : base.VisitExpressionStatement(node);

    public override SyntaxNode? VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node)
        => IsConditionalStatementBody(node)
            ? node.WithExpressionBody(null).WithBlock(Block(ConditionalStatement(node.ExpressionBody!)))
            : base.VisitSimpleLambdaExpression(node);

    public override SyntaxNode? VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node)
        => IsConditionalStatementBody(node)
            ? node.WithParameterList((ParameterListSyntax)Visit(node.ParameterList)!)
                .WithExpressionBody(null).WithBlock(Block(ConditionalStatement(node.ExpressionBody!)))
            : base.VisitParenthesizedLambdaExpression(node);

    private bool IsRewrittenConditional(ExpressionSyntax? expression)
        => expression is ConditionalAccessExpressionSyntax conditional && UsesExtension(conditional.WhenNotNull);

    /// <summary>True for <c>x =&gt; x?.Extension()</c> where the lambda returns nothing: its body is a
    /// statement, and the rewritten expression would not be one.</summary>
    private bool IsConditionalStatementBody(LambdaExpressionSyntax lambda)
        => IsRewrittenConditional(lambda.ExpressionBody)
            && _model.GetSymbolInfo(lambda).Symbol is IMethodSymbol method
            && (method.ReturnsVoid || (method.IsAsync && SymbolHelpers.IsVoidTaskLike(method.ReturnType)));

    /// <summary><c>a?.Rest;</c> as <c>if (a is { } x) { Rest(x); }</c>.</summary>
    private StatementSyntax ConditionalStatement(ExpressionSyntax expression)
    {
        if (!IsRewrittenConditional(expression))
        {
            return ExpressionStatement((ExpressionSyntax)Visit(expression)!);
        }

        var node = (ConditionalAccessExpressionSyntax)expression;
        var hasValue = HasValue(node, out var value);
        _conditionalReceivers.Push(value);
        var rest = ConditionalStatement(node.WhenNotNull);
        _conditionalReceivers.Pop();
        return IfStatement(hasValue, Block(rest));
    }
}
