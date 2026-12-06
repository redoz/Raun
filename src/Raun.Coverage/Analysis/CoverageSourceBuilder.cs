using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Raun.Coverage.Inventory;
using Raun.Coverage.MicrosoftXml;
using Raun.Reporting.Coverage;

namespace Raun.Coverage;

internal static class CoverageSourceBuilder
{
    public static ReportCoverageSource[] Build(IEnumerable<(InventoryBranch Branch, BranchCategory? Category, EvidenceStatus Status)> facts, CoverageObservations? observations = null)
    {
        var result = new List<ReportCoverageSource>();
        foreach (var group in facts.GroupBy(fact => fact.Branch.Syntax.SyntaxTree))
        {
            var tree = group.Key;
            var source = tree.GetText();
            var evidence = VerifiedRanges(group.First().Branch, observations);
            var measuredReasons = new Dictionary<SyntaxNode, string>();
            var measuredPairs = new Dictionary<SyntaxNode, CoverageResolver.PathPair>();
            if (observations?.Modules.Any(module => module.IsCoverlet) == true)
            {
                evidence = evidence.Select(item => item.Hit == CoverageHit.Yes && group.Any(fact =>
                    fact.Branch.Measurement == MeasurementKind.Expression
                    && item.Start.CompareTo(fact.Branch.Descriptor.Location.StartLinePosition) <= 0
                    && item.End.CompareTo(fact.Branch.Descriptor.Location.EndLinePosition) >= 0)
                    ? item with { Hit = CoverageHit.Partial } : item).ToArray();
                evidence = [.. evidence, .. Raun.Coverage.Coverlet.CoverletConditionalExecution.Build(group.Select(fact => fact.Branch), observations.Modules)];
            }
            else if (evidence.Length > 0)
            {
                var operands = new List<CoverageRange>();
                var edges = VerifiedRanges(group.First().Branch, observations, ".raun-edges");
                foreach (var fact in group)
                {
                    var paths = CoverageResolver.MeasuredPaths(fact.Branch, evidence, edges);
                    if (paths is { } measured) { measuredPairs.Add(fact.Branch.Syntax, measured); }
                    if (paths?.Reason is { } reason && fact.Status == EvidenceStatus.Incomplete)
                    {
                        measuredReasons.Add(fact.Branch.Syntax, reason);
                    }
                    if (fact.Branch.Descriptor.Form == BranchForm.ShortCircuit && fact.Branch.Syntax is BinaryExpressionSyntax binary
                        && paths is { } pair)
                    {
                        if (pair.First || pair.Second) { AddOperand(binary.Left); }
                        AddOperand(binary.Right, pair.First ? CoverageHit.Yes : CoverageHit.No);
                        continue;
                    }
                    if (CoverageResolver.TernaryOperands(fact.Branch, evidence) is not { } reached) { continue; }
                    AddOperand(reached.Left);
                    if (reached.Right is not null) { AddOperand(reached.Right); }
                }
                evidence = [.. evidence, .. operands];

                void AddOperand(ExpressionSyntax operand, CoverageHit hit = CoverageHit.Yes)
                {
                    // Entering an operand doesn't establish that a nested conditional or deferred body ran.
                    if (operand.DescendantNodesAndSelf().Any(node => node is AnonymousFunctionExpressionSyntax or QueryExpressionSyntax
                        or ConditionalExpressionSyntax or SwitchExpressionSyntax or ConditionalAccessExpressionSyntax or BinaryPatternSyntax
                        || node.IsKind(SyntaxKind.LogicalAndExpression) || node.IsKind(SyntaxKind.LogicalOrExpression)
                        || node.IsKind(SyntaxKind.CoalesceExpression))) { return; }
                    var span = operand.GetLocation().GetLineSpan();
                    operands.Add(new(evidence[0].Source, span.StartLinePosition, span.EndLinePosition, hit));
                }
            }
            var ranges = group.Select(fact =>
            {
                var branchSpan = fact.Branch.Syntax.Span;
                var startLine = source.Lines.GetLineFromPosition(branchSpan.Start).LineNumber;
                var endLine = source.Lines.GetLineFromPosition(Math.Max(branchSpan.Start, branchSpan.End - 1)).LineNumber;
                var start = Math.Max(0, startLine - 2);
                var end = Math.Min(source.Lines.Count - 1, endLine + 2);
                // Context lines can introduce a second measured expression. Show the extent
                // of that measurement rather than cutting it off at the preview boundary.
                var first = start;
                var last = end;
                foreach (var item in evidence)
                {
                    var lastLine = item.End.Character == 0 ? item.End.Line - 1 : item.End.Line;
                    if (item.Start.Line >= 0 && lastLine < source.Lines.Count && item.Start.Line <= end && lastLine >= start)
                    {
                        first = Math.Min(first, item.Start.Line);
                        last = Math.Max(last, lastLine);
                    }
                }
                return (Start: first, End: last);
            }).Distinct().OrderBy(range => range.Start).ThenBy(range => range.End).ToArray();
            var merged = new List<(int Start, int End)>();
            foreach (var range in ranges)
            {
                if (merged.Count > 0 && range.Start <= merged[^1].End + 1)
                {
                    merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, range.End));
                }
                else { merged.Add(range); }
            }
            foreach (var range in merged)
            {
                var span = Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(source.Lines[range.Start].Start, source.Lines[range.End].End);
                var tokens = new List<ReportCoverageToken>();
                foreach (var token in tree.GetRoot().DescendantTokens(span))
                {
                    var kind = SyntaxFacts.IsKeywordKind(token.Kind()) ? "keyword"
                        : token.IsKind(SyntaxKind.NumericLiteralToken) ? "number"
                        : token.Kind().ToString().Contains("String", StringComparison.Ordinal) || token.IsKind(SyntaxKind.CharacterLiteralToken) ? "string" : null;
                    if (kind is not null) { AddToken(token.Span, kind); }
                    foreach (var trivia in token.LeadingTrivia.Concat(token.TrailingTrivia))
                    {
                        if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
                            || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
                        { AddToken(trivia.Span, "comment"); }
                    }
                }
                var branches = group.Where(fact => span.Contains(fact.Branch.Syntax.SpanStart)).Select(fact =>
                    new ReportCoverageBranch(fact.Branch.Syntax.SpanStart - span.Start,
                        Math.Min(fact.Branch.Syntax.Span.End, span.End) - fact.Branch.Syntax.SpanStart, fact.Category, CoverageOutcome.Of(fact.Status).Outcome)
                    {
                        Reason = measuredReasons.GetValueOrDefault(fact.Branch.Syntax) ?? CoverageOutcome.Of(fact.Status).Reason,
                        Parts = BranchParts.Describe(fact.Branch, span.Start,
                            measuredPairs.TryGetValue(fact.Branch.Syntax, out var pair) ? pair : null,
                            observations?.Modules.Any(m => m.IsCoverlet) == true ? [] : evidence),
                        PathHits = evidence.Length == 0 ? [] : Raun.Coverage.Coverlet.CoverletBranchEvidence.PathHits(fact.Branch, observations?.Modules.Where(module => module.HasFrequencyCounts).ToArray() ?? []),
                    }).ToArray();
                result.Add(new ReportCoverageSource(tree.FilePath, range.Start + 1, source.ToString(span), tokens.OrderBy(token => token.Start).ToArray(), branches)
                {
                    Execution = evidence.Where(item => item.Start.Line >= 0 && item.End.Line < source.Lines.Count
                        && item.Start.Character <= source.Lines[item.Start.Line].Span.Length && item.End.Character <= source.Lines[item.End.Line].Span.Length)
                        .Select(item => (Item: item, Start: Math.Max(span.Start, source.Lines.GetPosition(item.Start)), End: Math.Min(span.End, source.Lines.GetPosition(item.End))))
                        .Where(item => item.End > item.Start).Select(item => new ReportCoverageExecution(item.Start - span.Start, item.End - item.Start,
                            item.Item.Hit == CoverageHit.Yes ? "executed" : item.Item.Hit == CoverageHit.No ? "missed" : "partial")
                        { ExecutionCount = item.Item.Hit == CoverageHit.Partial ? null : item.Item.ExecutionCount })
                        .OrderBy(item => item.Start).ToArray(),
                    NotExecutedLines = Enumerable.Range(range.Start, range.End - range.Start + 1).Where(line =>
                    {
                        var hits = evidence.Where(item => item.Start.Line <= line && (item.End.Line > line || item.End.Line == line && item.End.Character > 0)).ToArray();
                        return hits.Length > 0 && hits.All(item => item.Hit == CoverageHit.No);
                    }).Select(line => line + 1).ToArray(),
                });
                void AddToken(Microsoft.CodeAnalysis.Text.TextSpan tokenSpan, string kind)
                {
                    var start = Math.Max(span.Start, tokenSpan.Start);
                    var end = Math.Min(span.End, tokenSpan.End);
                    if (end > start) { tokens.Add(new ReportCoverageToken(start - span.Start, end - start, kind)); }
                }
            }
        }
        return result.ToArray();
    }
    private static CoverageRange[] VerifiedRanges(InventoryBranch branch, CoverageObservations? observations, string suffix = "")
    {
        var modules = observations?.Modules.Where(module => string.Equals(Path.GetFileNameWithoutExtension(module.Name), branch.Descriptor.Member.Assembly, StringComparison.Ordinal)).ToArray() ?? [];
        if (modules.Length == 0 || modules.Select(module => module.Id).Distinct(StringComparer.Ordinal).Count() != 1) { return []; }
        var countsAvailable = modules.All(module => module.HasFrequencyCounts);
        var ranges = modules.SelectMany(module => module.Ranges).Where(range => string.Equals(
            Path.GetFullPath(range.Source.Path.Replace(@"\\", @"\", StringComparison.Ordinal)), Path.GetFullPath(branch.Syntax.SyntaxTree.FilePath + suffix),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).ToArray();
        if (!ranges.Select(range => range.Source).Distinct().All(document => CoverageResolver.VerifySource(branch, document))) { return []; }
        return ranges.GroupBy(range => (range.Source, range.Start, range.End)).Select(group => group.First() with
        {
            ExecutionCount = countsAvailable && group.Count() == 1 ? group.First().ExecutionCount : null,
            Hit = group.Any(range => range.Hit == CoverageHit.Yes) ? CoverageHit.Yes
                : group.Any(range => range.Hit == CoverageHit.Partial) ? CoverageHit.Partial : CoverageHit.No,
        }).ToArray();
    }
}






