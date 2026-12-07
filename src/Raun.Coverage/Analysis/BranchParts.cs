using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Raun.Coverage.MicrosoftXml;
using Raun.Coverage.Inventory;
using Raun.Reporting.Coverage;

namespace Raun.Coverage;

internal static class BranchParts
{
    public static ReportCoveragePart[] Describe(InventoryBranch branch, int origin, CoverageResolver.PathPair? pair, CoverageRange[] evidence)
    {
        var syntax = branch.Syntax;
        var parts = new List<ReportCoveragePart>();
        switch (syntax)
        {
            case ConditionalExpressionSyntax ternary:
                AddCondition(ternary.Condition.Span);
                AddPath("True arm", ternary.QuestionToken.SpanStart, ternary.WhenTrue.Span.End, pair?.First);
                AddPath("False arm", ternary.ColonToken.SpanStart, ternary.WhenFalse.Span.End, pair?.Second);
                break;
            case IfStatementSyntax decision:
                AddCondition(TextSpan.FromBounds(decision.IfKeyword.SpanStart, decision.CloseParenToken.Span.End));
                AddPath("If body", decision.Statement.SpanStart, decision.Statement.Span.End, pair?.First);
                if (decision.Else is { } other) { AddPath("Else body", other.SpanStart, other.Span.End, pair?.Second); }
                break;
            case SwitchExpressionSyntax selection:
                foreach (var arm in selection.Arms)
                {
                    AddPath("Switch arm", arm.SpanStart, arm.Span.End, CoverageResolver.ExactHit(arm.Expression.GetLocation().GetLineSpan(), evidence));
                }
                break;
            case SwitchStatementSyntax selection:
                for (int i = 0; i < selection.Sections.Count; i++)
                {
                    var section = selection.Sections[i];
                    // Several case labels may lead to one body. Its entry does not identify a label.
                    var entry = branch.Outcomes[i];
                    var hit = entry.HasValue ? CoverageResolver.ExactHit(entry.Value, evidence) : null;
                    Add("Switch section", hit switch { true => "Entered", false => "Not entered", null => "Not measured" }, section.Span);
                }
                break;
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression):
                AddPath("Fallback", binary.OperatorToken.SpanStart, binary.Right.Span.End, pair?.Second);
                break;
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression):
                AddPath("Right operand", binary.OperatorToken.SpanStart, binary.Right.Span.End, pair?.First);
                break;
        }
        return [.. parts];

        void AddCondition(TextSpan span) => Add("Condition", pair switch
        {
            { First: true, Second: true } => "Both true and false",
            { First: true } => "True only",
            { Second: true } => "False only",
            null => "Not measured",
            _ => "No outcome observed",
        }, span);

        void AddPath(string label, int start, int end, bool? hit) =>
            Add(label, hit switch { true => "Taken", false => "Not taken", null => "Not measured" }, TextSpan.FromBounds(start, end));

        void Add(string label, string judgment, TextSpan span)
        {
            // Selecting an expression that constructs a callback does not execute the callback.
            var ranges = new List<ReportSourceRange>();
            int position = span.Start;
            foreach (var lambda in syntax.DescendantNodes(span, descendIntoChildren: n => n is not AnonymousFunctionExpressionSyntax)
                .OfType<AnonymousFunctionExpressionSyntax>())
            {
                if (!span.Contains(lambda.Body.Span)) { continue; }
                Append(lambda.Body.SpanStart);
                position = lambda.Body.Span.End;
            }
            Append(span.End);
            parts.Add(new(label, judgment, ranges));
            void Append(int end)
            {
                if (end > position) { ranges.Add(new(position - origin, end - position)); }
            }
        }
    }
}
