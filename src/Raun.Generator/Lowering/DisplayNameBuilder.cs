using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Raun.Generator.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Raun.Generator.Lowering;

/// <summary>The folded discovery template and the optional title builder, which reads __inputs and
/// __formatting.</summary>
internal readonly record struct LoweredDisplayName(string Template, ExpressionSyntax? TitleExpression, ExpressionSyntax? CompletedTitleExpression);

/// <summary>
/// Builds a step's display name from its <c>[StepName]</c> template: constant placeholders are
/// folded into a literal, and runtime ones — a member path such as <c>{specification.Outcome}</c>
/// always is — feed a message builder. A fully constant name needs no runtime expression.
/// </summary>
internal static class DisplayNameBuilder
{
    /// <summary>The display name for one call, from the title selected for it: every placeholder binds,
    /// and the call supplies every parameter they show. A null title shows the method's name.
    /// <paramref name="written"/> are the arguments as the scenario wrote them (for constant folding),
    /// <paramref name="values"/> the same arguments as the running title reads them, and
    /// <paramref name="lowering"/> as they were lowered, index for index.</summary>
    public static LoweredDisplayName Build(
        SemanticModel model,
        IMethodSymbol method,
        IReadOnlyList<TitlePart>? title,
        SeparatedSyntaxList<ArgumentSyntax> written,
        IReadOnlyList<ArgumentSyntax> values,
        LoweredCall lowering,
        bool listsParams)
    {
        if (title is null)
        {
            return new LoweredDisplayName(method.Name, null, null);
        }

        var constant = new StringBuilder();
        var message = new Message();
        var returns = new List<ReturnHole>();

        foreach (var part in title)
        {
            if (part.Path is not { } path)
            {
                constant.Append(part.Text);
                message.Append(part.Text);
                continue;
            }

            var placeholderText = part.Text;
            if (path.ReturnType is { } resultType)
            {
                returns.Add(new ReturnHole(message.MarkReturn(), TypeSyntaxFactory.From(resultType), path.Format, path.Alignment));
                if (path.Fallback is not { } fallback)
                {
                    constant.Append(path.Align("…"));
                    message.AppendUnavailableReturn(path.Alignment);
                    continue;
                }

                placeholderText = path.FallbackText ?? "";
                path = fallback;
            }

            var parameter = path.Parameter!;
            var value = AsParameter(parameter.Type, CallArguments.ValueOf(parameter, written, values, listsParams)!);
            var isKey = path.Members.Count == 0 && AttributeReader.ResourceKeyType(parameter) is not null;
            message.Append(isKey ? ResourceKeyBinding.Apply(parameter, value) : path.Walk(value), path.Format, path.Alignment);

            // A key shows its resource, a member path what it projects, and listed params values their
            // collection. None of those is the compile-time constant the argument may be.
            var index = CallArguments.IndexOf(written, parameter.Name, parameter.Ordinal);
            var folded = isKey || path.Members.Count > 0 || (parameter.IsParams && listsParams)
                ? null
                : Fold(path, model.GetConstantValue(written[index].Expression), lowering.Arguments[index].Node.Expression);
            constant.Append(folded ?? "{" + placeholderText + "}");
        }

        return new LoweredDisplayName(constant.ToString(), message.Build(),
            returns.Count == 0 ? null : CompletedTitle(returns, message.PartCount));
    }

    /// <summary>Binds the value as the called method does before accessing members or inferring the
    /// formatter's generic type: the producer may return a more concrete type than the parameter. An
    /// anonymous type is the argument's own already, and values listed for a span are an array.</summary>
    private static ExpressionSyntax AsParameter(ITypeSymbol parameter, ExpressionSyntax value)
        => SymbolHelpers.ContainsAnonymousType(parameter) || (parameter.IsRefLikeType && value is ArrayCreationExpressionSyntax)
            ? value
            : CastExpression(TypeSyntaxFactory.FromAnnotated(parameter), ParenthesizedExpression(value));

    /// <summary>A constant folds into the name, formatted as the run time would format it. So does a
    /// lowered argument made only of literals when there is no format: a LINQ unroll binds its
    /// loop variable to a literal, and <c>$"user-{i}"</c> becomes "user-1" — each unrolled step then
    /// lists under its own name at discovery time, not three "{name}" entries.</summary>
    private static string? Fold(PlaceholderPath path, Optional<object?> constant, ExpressionSyntax lowered)
    {
        if (constant.HasValue && (path.FormatConstant(constant.Value) ?? (path.Format is null ? "" : null)) is { } formatted)
        {
            return formatted;
        }

        return path.Format is null && TryFoldLiterals(lowered, out var folded) ? path.Align(folded!) : null;
    }

    private readonly record struct ReturnHole(int Index, TypeSyntax Type, string? Format, int Alignment);

    private static ParenthesizedLambdaExpressionSyntax CompletedTitle(IReadOnlyList<ReturnHole> holes, int partCount)
    {
        var title = IdentifierName("__title");
        var output = IdentifierName("__output");
        var parts = Access(title, "Parts");
        var statements = new List<StatementSyntax>
        {
            IfStatement(BinaryExpression(SyntaxKind.LogicalOrExpression,
                IsPatternExpression(output, ConstantPattern(LiteralExpression(SyntaxKind.NullLiteralExpression))),
                BinaryExpression(SyntaxKind.NotEqualsExpression, Access(parts, "Count"), Literals.Num(partCount))),
                Block(ReturnStatement(title))),
            LocalDeclarationStatement(VariableDeclaration(IdentifierName("var"))
                .WithVariables(SingletonSeparatedList(VariableDeclarator(Identifier("__parts"))
                    .WithInitializer(EqualsValueClause(ObjectCreationExpression(
                            Names.Generic(Names.Global("System", "Collections", "Generic"), "List", Names.Global("Raun", "StepMessagePart")))
                        .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(parts))))))))),
        };
        foreach (var hole in holes)
        {
            var replacement = new Message();
            replacement.Append(CastExpression(hole.Type, output), hole.Format, hole.Alignment);
            statements.Add(ExpressionStatement(AssignmentExpression(SyntaxKind.SimpleAssignmentExpression,
                At(IdentifierName("__parts"), hole.Index), At(Access(replacement.Build()!, "Parts"), 0))));
        }
        statements.Add(ReturnStatement(ObjectCreationExpression(Names.Global("Raun", "StepMessage"))
            .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(IdentifierName("__parts")))))));
        return ParenthesizedLambdaExpression().WithModifiers(TokenList(Token(SyntaxKind.StaticKeyword)))
            .WithParameterList(ParameterList(SeparatedList(new[]
            {
                Parameter(Identifier("__title")), Parameter(Identifier("__output")), Parameter(Identifier("__formatting")),
            }))).WithBlock(Block(statements));
    }

    private static MemberAccessExpressionSyntax Access(ExpressionSyntax expression, string name)
        => MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, expression, IdentifierName(name));

    private static ElementAccessExpressionSyntax At(ExpressionSyntax expression, int index)
        => ElementAccessExpression(expression).WithArgumentList(BracketedArgumentList(SingletonSeparatedList(Argument(Literals.Num(index)))));

    /// <summary>Feeds typed runtime values to the same formatting policy as notes and logs.</summary>
    private sealed class Message
    {
        private ExpressionSyntax _builder = ObjectCreationExpression(Names.Global("Raun", "StepMessageBuilder"))
            .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(IdentifierName("__formatting")))));
        private readonly StringBuilder _pending = new();
        private bool _anyHole;
        public int PartCount { get; private set; }

        public int MarkReturn()
        {
            Flush();
            return PartCount;
        }

        public void AppendUnavailableReturn(int alignment)
        {
            Append(alignment < 0 ? "…".PadRight(-alignment) : "…".PadLeft(alignment));
            Flush();
            _anyHole = true;
        }

        public void Append(string text) => _pending.Append(text);

        public void Append(ExpressionSyntax value, string? format, int alignment = 0)
        {
            Flush();
            var arguments = new List<ArgumentSyntax> { Argument(value) };
            if (format is not null)
            {
                arguments.Add(Argument(LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(format)))
                    .WithNameColon(NameColon(IdentifierName("format"))));
            }

            if (alignment != 0) arguments.Add(Argument(Literals.Num(alignment)).WithNameColon(NameColon(IdentifierName("alignment"))));
            Call("AppendFormatted", arguments);
            _anyHole = true;
            PartCount++;
        }

        public ExpressionSyntax? Build()
        {
            if (!_anyHole)
            {
                return null;
            }

            Flush();
            Call("Build", []);
            return _builder;
        }

        private void Flush()
        {
            if (_pending.Length == 0)
            {
                return;
            }

            Call("AppendLiteral", [Argument(LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(_pending.ToString())))]);
            _pending.Clear();
            PartCount++;
        }

        private void Call(string name, IEnumerable<ArgumentSyntax> arguments)
            => _builder = InvocationExpression(MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                    _builder, IdentifierName(name)))
                .WithArgumentList(ArgumentList(SeparatedList(arguments)));
    }

    /// <summary>Folds an expression made only of literals: a literal itself, a parenthesized one, or
    /// an interpolated string whose every hole is such an expression (no alignment or format clause).
    /// Purely syntactic, so it works on lowered nodes the semantic model has never seen. False for
    /// anything that needs evaluation.</summary>
    private static bool TryFoldLiterals(ExpressionSyntax expression, out string? text)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.Token.Value is not null:
                text = literal.Token.Value is string s ? s : System.Convert.ToString(literal.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
                return text is not null;

            case ParenthesizedExpressionSyntax when Literals.ValueOfVariable(expression) is { } known:
                return TryFoldLiterals(known, out text);

            case ParenthesizedExpressionSyntax parenthesized:
                return TryFoldLiterals(parenthesized.Expression, out text);

            case InterpolatedStringExpressionSyntax interpolated:
                var builder = new StringBuilder();
                foreach (var content in interpolated.Contents)
                {
                    switch (content)
                    {
                        case InterpolatedStringTextSyntax part:
                            builder.Append(part.TextToken.ValueText);
                            break;
                        case InterpolationSyntax { AlignmentClause: null, FormatClause: null } hole
                            when TryFoldLiterals(hole.Expression, out var holeText):
                            builder.Append(holeText);
                            break;
                        default:
                            text = null;
                            return false;
                    }
                }

                text = builder.ToString();
                return true;

            default:
                text = null;
                return false;
        }
    }
}
