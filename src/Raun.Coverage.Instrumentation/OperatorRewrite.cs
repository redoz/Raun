using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>Adds operator probes to conditions and statements that are otherwise left as they are.</summary>
internal sealed class OperatorRewrite : IBranchRewrite
{
    public IEnumerable<SourceEdit> Edits(SourceFile file)
    {
        foreach (var (span, mapping) in file.Operators.Sites.Select(Unit).OfType<(TextSpan, SyntaxNode)>().Distinct())
        {
            // Keep each rewritten sequence point mapped to its original extent. In particular, inserting
            // physical lines inside a condition would move its recorded end past the source.
            if (!file.Eligibility.CanEdit(mapping)
                || mapping.DescendantNodesAndSelf().Any(n => n is AnonymousFunctionExpressionSyntax or SwitchExpressionSyntax)) { continue; }
            var members = new List<ProbeMember>();
            var rendered = file.Operators.Render(span, members);
            var writer = new ProbeWriter(file).Mapped(mapping.GetLocation().GetLineSpan().Span, rendered, mapping.SpanStart - span.Start + 1);
            yield return new(EditKind.Operators, [new(span, writer.ToString())], members);
        }
    }

    /// <summary>The smallest text around an operator that directives can surround, and the node it maps to.</summary>
    private static (TextSpan Span, SyntaxNode Mapping)? Unit(BinaryExpressionSyntax site)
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
