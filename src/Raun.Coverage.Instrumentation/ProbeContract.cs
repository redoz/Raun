using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>
/// What the branch rewriter writes and the coverage resolver reads. This file is compiled into both
/// Raun.Coverage.Instrumentation and Raun.Coverage, so the two cannot disagree.
/// </summary>
internal static class ProbeContract
{
    /// <summary>
    /// Appended to a source path to name the symbol document that holds its edge probes. The document has the
    /// source file's checksum and keeps synthetic statements out of the source's own ranges.
    /// </summary>
    public const string EdgeDocumentSuffix = ".raun-edges";

    /// <summary>
    /// The range of one edge of a decision: the first (0) or second (1) character of the token that makes it.
    /// </summary>
    public static LinePositionSpan Edge(LinePosition token, int edge)
        => new(new(token.Line, token.Character + edge), new(token.Line, token.Character + edge + 1));

    /// <summary>
    /// Whether entering the operand says that all of it ran. It does not when the operand makes a decision of its
    /// own or holds code that runs later.
    /// </summary>
    public static bool RunsAsAWhole(ExpressionSyntax operand)
        => !operand.DescendantNodesAndSelf().Any(node => node is AnonymousFunctionExpressionSyntax or QueryExpressionSyntax
            or ConditionalExpressionSyntax or SwitchExpressionSyntax or ConditionalAccessExpressionSyntax or BinaryPatternSyntax
            || node.IsKind(SyntaxKind.LogicalAndExpression) || node.IsKind(SyntaxKind.LogicalOrExpression)
            || node.IsKind(SyntaxKind.CoalesceExpression));
}
