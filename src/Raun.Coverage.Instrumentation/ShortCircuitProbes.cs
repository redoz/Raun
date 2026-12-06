using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

internal sealed class ShortCircuitProbes
{
    private readonly List<BinaryExpressionSyntax> _sites = [];
    private readonly HashSet<int> _used = [];
    private readonly SourceText _text;
    private readonly string _type;
    private readonly string _path;

    public ShortCircuitProbes(SyntaxNode root, SemanticModel model, string name, string path)
    {
        _text = root.SyntaxTree.GetText();
        _type = "__RaunShortCircuit_" + name;
        _path = path;
        foreach (var binary in root.DescendantNodes().OfType<BinaryExpressionSyntax>())
        {
            if (!(binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression))
                || binary.ContainsDirectives || model.GetConstantValue(binary.Left).HasValue
                || model.GetTypeInfo(binary.Left).Type?.SpecialType != SpecialType.System_Boolean
                || model.GetTypeInfo(binary.Right).Type?.SpecialType != SpecialType.System_Boolean
                || model.GetOperation(binary) is not IBinaryOperation { OperatorMethod: null,
                    LeftOperand.Type.SpecialType: SpecialType.System_Boolean, RightOperand.Type.SpecialType: SpecialType.System_Boolean }) { continue; }
            if (binary.Ancestors().Any(n => n is AttributeSyntax or QueryExpressionSyntax or InterpolationSyntax
                || n is AnonymousFunctionExpressionSyntax lambda && model.GetTypeInfo(lambda).ConvertedType is INamedTypeSymbol target
                    && target.OriginalDefinition.ToDisplayString() == "System.Linq.Expressions.Expression<TDelegate>")) { continue; }
            // Do not change the string the compiler supplies for an omitted CallerArgumentExpression.
            if (binary.Ancestors().OfType<ArgumentListSyntax>().Any(args => model.GetSymbolInfo(args.Parent!).Symbol is IMethodSymbol method
                && method.Parameters.Any(p => p.GetAttributes().Any(a =>
                    a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CallerArgumentExpressionAttribute")))) { continue; }
            _sites.Add(binary);
        }
    }

    public IEnumerable<(TextSpan Span, SyntaxNode Mapping)> SourceUnits()
    {
        // Keep each rewritten sequence point mapped to its original extent. In particular,
        // inserting physical lines inside a condition would move its DAMD end past the source.
        return _sites.Select(Unit).Where(unit => unit.HasValue).Select(unit => unit!.Value).Distinct()
            .Where(unit => !unit.Mapping.DescendantNodesAndSelf().Any(n => n is AnonymousFunctionExpressionSyntax or SwitchExpressionSyntax));

        static (TextSpan Span, SyntaxNode Mapping)? Unit(BinaryExpressionSyntax site)
        {
            foreach (var node in site.Ancestors())
            {
                switch (node)
                {
                    case IfStatementSyntax s when s.Condition.Span.Contains(site.Span):
                        return (TextSpan.FromBounds(s.IfKeyword.SpanStart, s.CloseParenToken.Span.End), s.Condition);
                    case WhileStatementSyntax s when s.Condition.Span.Contains(site.Span):
                        return (TextSpan.FromBounds(s.WhileKeyword.SpanStart, s.CloseParenToken.Span.End), s.Condition);
                    case ArrowExpressionClauseSyntax a:
                        return (a.Span, a.Expression);
                    case ForStatementSyntax { Condition: { } condition } when condition.Span.Contains(site.Span):
                        return (condition.Span, condition);
                    case DoStatementSyntax s when s.Condition.Span.Contains(site.Span):
                        return (TextSpan.FromBounds(s.WhileKeyword.SpanStart, s.SemicolonToken.Span.End), s.Condition);
                    case LambdaExpressionSyntax { ExpressionBody: { } body }:
                        return (body.Span, body);
                    case WhenClauseSyntax guard:
                        return (guard.Span, guard.Condition);
                    case ReturnStatementSyntax or ExpressionStatementSyntax or LocalDeclarationStatementSyntax:
                        return (node.Span, node);
                    case StatementSyntax or AnonymousFunctionExpressionSyntax:
                        return null;
                }
            }
            return null;
        }
    }

    public void EmitUnit(StringBuilder output, TextSpan span, SyntaxNode mapping)
    {
        var source = mapping.GetLocation().GetLineSpan();
        var start = source.StartLinePosition;
        var end = source.EndLinePosition;
        var rendered = Render(span);
        output.AppendLine(CultureInfo.InvariantCulture, $"#line ({start.Line + 1}, {start.Character + 1}) - ({end.Line + 1}, {end.Character}) {mapping.SpanStart - span.Start + 1} {_path}");
        output.AppendLine(rendered);
    }

    public string Render(TextSpan span)
    {
        var inserts = new List<(int Position, string Code)>();
        foreach (var site in _sites.Where(s => span.Contains(s.Span)))
        {
            var id = site.OperatorToken.SpanStart;
            _used.Add(id);
            var call = "global::" + _type + ".P" + id.ToString(CultureInfo.InvariantCulture);
            var and = site.IsKind(SyntaxKind.LogicalAndExpression);
            // Literal branches retain flow analysis (e.g. `x is T t && t.Valid`).
            var unreachable = " : throw new global::System.InvalidOperationException())";
            inserts.Add((site.Left.SpanStart, "(("));
            inserts.Add((site.Left.Span.End, ") ? (" + call + (and ? "(true)" : "(false)") + " ? true" + unreachable
                + " : (" + call + (and ? "(false)" : "(true)") + " ? false" + unreachable + ")"));
        }
        if (inserts.Count == 0) { return _text.ToString(span); }
        var output = new StringBuilder();
        var position = span.Start;
        foreach (var group in inserts.OrderBy(i => i.Position).GroupBy(i => i.Position))
        {
            output.Append(_text.ToString(TextSpan.FromBounds(position, group.Key)));
            foreach (var insert in group) { output.Append(insert.Code); }
            position = group.Key;
        }
        return output.Append(_text.ToString(TextSpan.FromBounds(position, span.End))).ToString();
    }

    public string? Helpers(string edges, string checksum)
    {
        if (_used.Count == 0) { return null; }
        var output = new StringBuilder();
        output.AppendLine(CultureInfo.InvariantCulture, $"#pragma checksum {edges} \"{{8829d00f-11b8-4213-878b-770e8597ac16}}\" \"{checksum}\"");
        output.AppendLine(CultureInfo.InvariantCulture, $"#pragma checksum {_path} \"{{8829d00f-11b8-4213-878b-770e8597ac16}}\" \"{checksum}\"");
        output.AppendLine("#line hidden").Append("internal static class ").AppendLine(_type).AppendLine("{");
        foreach (var site in _sites.Where(s => _used.Contains(s.OperatorToken.SpanStart)))
        {
            var p = site.OperatorToken.GetLocation().GetLineSpan().StartLinePosition;
            output.AppendLine(CultureInfo.InvariantCulture, $"internal static bool P{site.OperatorToken.SpanStart}(bool enter) {{");
            output.AppendLine("if (enter) {");
            for (var edge = 0; edge < 2; edge++)
            {
                var column = p.Character + edge + 1;
                output.AppendLine(CultureInfo.InvariantCulture, $"#line ({p.Line + 1}, {column}) - ({p.Line + 1}, {column}) 7 {edges}");
                output.AppendLine("global::System.GC.KeepAlive(null);").AppendLine("#line hidden");
                if (edge == 0) { EmitOperand(site.Right); }
                output.AppendLine("return true;").AppendLine("}");
            }
        }
        return output.AppendLine("}").ToString();

        void EmitOperand(ExpressionSyntax operand)
        {
            // Entering an expression does not mean all of its nested or deferred code ran.
            if (operand.DescendantNodesAndSelf().Any(n => n is AnonymousFunctionExpressionSyntax or QueryExpressionSyntax
                or ConditionalExpressionSyntax or SwitchExpressionSyntax or ConditionalAccessExpressionSyntax or BinaryPatternSyntax
                || n.IsKind(SyntaxKind.LogicalAndExpression) || n.IsKind(SyntaxKind.LogicalOrExpression) || n.IsKind(SyntaxKind.CoalesceExpression))) { return; }
            var location = operand.GetLocation().GetLineSpan();
            var start = location.StartLinePosition;
            var end = location.EndLinePosition;
            output.AppendLine(CultureInfo.InvariantCulture, $"#line ({start.Line + 1}, {start.Character + 1}) - ({end.Line + 1}, {end.Character}) 1 {_path}");
            output.AppendLine("global::System.GC.KeepAlive(null);").AppendLine("#line hidden");
        }
    }
}
