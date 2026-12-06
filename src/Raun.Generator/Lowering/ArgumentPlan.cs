using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Raun.Generator.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;
using static Raun.Generator.Syntax.Literals;

namespace Raun.Generator.Lowering;

/// <summary>Where a step call's arguments are evaluated. Each one runs once, whatever reads it.</summary>
internal enum ArgumentStrategy
{
    /// <summary>In the call itself: nothing but the step reads them.</summary>
    Direct,

    /// <summary>Before the step starts, into slots that the title, the resource claims and the call read.</summary>
    Captured,

    /// <summary>Into locals inside the step's delegate, for arguments no slot can hold: a reference to a
    /// variable, a ref struct.</summary>
    Inline,
}

/// <summary>How one step call's arguments are emitted. The strategy is chosen from what the step
/// declares and how it is called, before any of the syntax below is built.</summary>
internal sealed class ArgumentPlan
{
    private ArgumentPlan(ArgumentStrategy strategy, IReadOnlyList<ArgumentSyntax> call, IReadOnlyList<ArgumentSyntax> title)
    {
        Strategy = strategy;
        Call = call;
        Title = title;
    }

    public ArgumentStrategy Strategy { get; }

    /// <summary>The arguments the call passes, which the resource claims read too.</summary>
    public IReadOnlyList<ArgumentSyntax> Call { get; }

    /// <summary>The same arguments as the title reads them, which may be without the step having started.</summary>
    public IReadOnlyList<ArgumentSyntax> Title { get; }

    /// <summary>For <see cref="ArgumentStrategy.Captured"/>, the delegate that fills the slots.</summary>
    public ExpressionSyntax? Prepare { get; private init; }

    /// <summary>For <see cref="ArgumentStrategy.Inline"/>, the declarations of the locals.</summary>
    public IReadOnlyList<StatementSyntax> Locals { get; private init; } = [];

    /// <param name="model">The scenario's semantic model.</param>
    /// <param name="written">The arguments as the scenario wrote them.</param>
    /// <param name="lowering">The same arguments, lowered.</param>
    /// <param name="observed">Whether the step's title or a resource claim reads an argument.</param>
    /// <param name="knownValue">Marks a lowered value that is known without running anything.</param>
    public static ArgumentPlan For(
        SemanticModel model, SeparatedSyntaxList<ArgumentSyntax> written, LoweredCall lowering, bool observed, SyntaxAnnotation knownValue)
    {
        var lowered = lowering.Arguments.Select(argument => argument.Node).ToList();
        if (!observed)
        {
            // The call already evaluates each argument once. Keep it as it is, including
            // by-reference locations and values that cannot be boxed.
            return new ArgumentPlan(ArgumentStrategy.Direct, lowered, lowered);
        }

        var passing = written.Select((argument, i) => PassingKind(model, argument, lowered[i].Expression)).ToList();
        return passing.Any(kind => kind != RefKind.None)
            || written.Any(argument => model.GetTypeInfo(argument.Expression).ConvertedType?.IsRefLikeType == true)
                ? InLocals(model, written, lowered, passing)
                : InSlots(model, written, lowering, lowered, knownValue);
    }

    private static ArgumentPlan InSlots(
        SemanticModel model, SeparatedSyntaxList<ArgumentSyntax> written, LoweredCall lowering, List<ArgumentSyntax> lowered, SyntaxAnnotation knownValue)
    {
        var statements = new List<StatementSyntax>();
        var call = new List<ArgumentSyntax>();
        var title = new List<ArgumentSyntax>();
        for (var a = 0; a < lowered.Count; a++)
        {
            var value = lowered[a].Expression;
            var type = model.GetTypeInfo(written[a].Expression).ConvertedType!;
            statements.Add(Local(a, DeclaredType(type), value));

            var read = ReadSlot(a, type, value);
            call.Add(lowered[a].WithExpression(read));

            // Skipped titles may reuse constants or an existing producer value. Never evaluate
            // an argument factory, projection, or user conversion to manufacture a skipped value.
            var safeFallback = !SymbolHelpers.ContainsAnonymousType(type)
                && !model.GetConversion(written[a].Expression).IsUserDefined
                && (model.GetConstantValue(written[a].Expression).HasValue
                    || (written[a].Expression is IdentifierNameSyntax && lowering.Arguments[a].Reads.Count > 0)
                    || value is LiteralExpressionSyntax
                    || value.HasAnnotation(knownValue));
            title.Add(lowered[a].WithExpression(safeFallback
                ? read.AddArgumentListArguments(
                    Argument(ParenthesizedLambdaExpression().WithExpressionBody(value)),
                    Argument(LiteralExpression(SyntaxKind.TrueLiteralExpression)))
                : read));
        }

        statements.Add(ReturnStatement(ArrayCreationExpression(
            ArrayType(NullableType(PredefinedType(Token(SyntaxKind.ObjectKeyword))))
                .WithRankSpecifiers(SingletonList(ArrayRankSpecifier(
                    SingletonSeparatedList<ExpressionSyntax>(OmittedArraySizeExpression())))))
            .WithInitializer(InitializerExpression(
                SyntaxKind.ArrayInitializerExpression,
                SeparatedList<ExpressionSyntax>(lowered.Select((_, a) => LocalName(a)))))));
        return new ArgumentPlan(ArgumentStrategy.Captured, call, title)
        {
            Prepare = SimpleLambdaExpression(Parameter(Identifier("__inputs")))
                .WithModifiers(TokenList(Token(SyntaxKind.StaticKeyword))).WithBlock(Block(statements)),
        };
    }

    /// <summary><c>__inputs.GetArgument&lt;T&gt;(a)</c>. An anonymous type has no name to write there, so
    /// a lambda stands witness for it: captured inputs never call it, and unstarted inputs throw.</summary>
    private static InvocationExpressionSyntax ReadSlot(int argument, ITypeSymbol type, ExpressionSyntax value)
    {
        var inferred = SymbolHelpers.ContainsAnonymousType(type);
        SimpleNameSyntax getter = inferred ? IdentifierName("GetArgument") : GenericName(Identifier("GetArgument"))
            .WithTypeArgumentList(TypeArgumentList(SingletonSeparatedList(DeclaredType(type))));
        var read = InvocationExpression(MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression, IdentifierName("__inputs"), getter))
            .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(Num(argument)))));
        return inferred
            ? read.AddArgumentListArguments(Argument(ParenthesizedLambdaExpression().WithExpressionBody(value)))
            : read;
    }

    private static ArgumentPlan InLocals(
        SemanticModel model, SeparatedSyntaxList<ArgumentSyntax> written, List<ArgumentSyntax> lowered, List<RefKind> passing)
    {
        var statements = new List<StatementSyntax>();
        for (var a = 0; a < lowered.Count; a++)
        {
            var type = DeclaredType(model.GetTypeInfo(written[a].Expression).ConvertedType!);
            var value = lowered[a].Expression;
            if (written[a].RefKindKeyword.IsKind(SyntaxKind.OutKeyword)
                && (written[a].Expression is DeclarationExpressionSyntax
                    || model.GetOperation(written[a].Expression) is IDiscardOperation))
            {
                value = PostfixUnaryExpression(SyntaxKind.SuppressNullableWarningExpression, DefaultExpression(type));
            }
            else if (passing[a] != RefKind.None)
            {
                // Keep the location itself, including factory/index evaluation, exactly once.
                var reference = RefType(type);
                type = passing[a] is RefKind.In or RefKind.RefReadOnlyParameter
                    ? reference.WithReadOnlyKeyword(Token(SyntaxKind.ReadOnlyKeyword))
                    : reference;
                value = RefExpression(value);
            }

            statements.Add(Local(a, type, value));
        }

        var locals = lowered.Select((argument, a) => argument.WithExpression(LocalName(a))).ToList();
        return new ArgumentPlan(ArgumentStrategy.Inline, locals, locals) { Locals = statements };
    }

    private static IdentifierNameSyntax LocalName(int argument)
        => IdentifierName("__arg" + argument.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static LocalDeclarationStatementSyntax Local(int argument, TypeSyntax type, ExpressionSyntax value)
        => LocalDeclarationStatement(VariableDeclaration(type)
            .WithVariables(SingletonSeparatedList(VariableDeclarator(LocalName(argument).Identifier)
                .WithInitializer(EqualsValueClause(value)))));

    private static TypeSyntax DeclaredType(ITypeSymbol type)
        => SymbolHelpers.ContainsAnonymousType(type) ? IdentifierName("var") : TypeSyntaxFactory.FromAnnotated(type);

    private static RefKind PassingKind(SemanticModel model, ArgumentSyntax argument, ExpressionSyntax lowered)
    {
        if (argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword)) { return RefKind.Ref; }
        if (argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword)) { return RefKind.Out; }
        if (argument.RefKindKeyword.IsKind(SyntaxKind.InKeyword)) { return RefKind.In; }
        if (model.GetOperation(argument) is not IArgumentOperation
            { Parameter.RefKind: RefKind.In or RefKind.RefReadOnlyParameter })
        {
            return RefKind.None;
        }

        var info = model.GetTypeInfo(argument.Expression);
        if (!SymbolEqualityComparer.Default.Equals(info.Type, info.ConvertedType)) { return RefKind.None; }

        // A re-hosted producer Get is a value temporary, even when its authored local was a location.
        return IsAddressable(model.GetOperation(argument.Expression)) && lowered is not CastExpressionSyntax
            ? RefKind.In : RefKind.None;
    }

    private static bool IsAddressable(IOperation? operation) => operation switch
    {
        IFieldReferenceOperation field => field.Field.IsStatic
            || field.Instance?.Type?.IsValueType != true || IsAddressable(field.Instance),
        IArrayElementReferenceOperation => true,
        IPropertyReferenceOperation property => property.Property.ReturnsByRef || property.Property.ReturnsByRefReadonly,
        IInvocationOperation invocation => invocation.TargetMethod.ReturnsByRef || invocation.TargetMethod.ReturnsByRefReadonly,
        // Producer locals are re-hosted as Get<T> return values, not assignable struct receivers.
        _ => false,
    };
}
