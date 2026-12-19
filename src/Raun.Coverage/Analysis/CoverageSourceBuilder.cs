using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Raun.Coverage.Inventory;
using Raun.Coverage.MicrosoftXml;
using Raun.Reporting.Coverage;

namespace Raun.Coverage;

internal static class CoverageSourceBuilder
{
    public static ReportCoverageSource[] Build(IEnumerable<(InventoryBranch Branch, BranchCategory? Category, EvidenceStatus Status)> facts, CoverageEvidence? collected = null)
    {
        var result = new List<ReportCoverageSource>();
        foreach (var group in facts.GroupBy(fact => fact.Branch.Syntax.SyntaxTree))
        {
            var tree = group.Key;
            var source = tree.GetText();
            var index = collected?.PreviewIndex(group.First().Branch) ?? new SourceRangeIndex([]);
            var partial = new HashSet<int>();
            var extra = new SourceRangeIndex([]);
            var measuredReasons = new Dictionary<SyntaxNode, string>();
            var measuredPairs = new Dictionary<SyntaxNode, CoverageResolver.PathPair>();
            if (collected?.IsCoverlet == true)
            {
                foreach (var fact in group.Where(fact => fact.Branch.Measurement == MeasurementKind.Expression))
                {
                    var location = fact.Branch.Descriptor.Location;
                    foreach (var (item, order) in index.Overlapping(location.StartLinePosition.Line, location.StartLinePosition.Line))
                    {
                        if (item.Hit == CoverageHit.Yes && item.Start <= location.StartLinePosition && item.End >= location.EndLinePosition)
                        {
                            partial.Add(order);
                        }
                    }
                }
                extra = new SourceRangeIndex(Coverlet.CoverletConditionalExecution.Build(group.Select(fact => fact.Branch), collected));
            }
            else
            {
                foreach (var fact in group)
                {
                    if (CoverageResolver.MeasuredPaths(fact.Branch, index) is not { } measured) { continue; }
                    measuredPairs.Add(fact.Branch.Syntax, measured);
                    if (measured.Reason is { } reason && fact.Status == EvidenceStatus.Incomplete) { measuredReasons.Add(fact.Branch.Syntax, reason); }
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
                foreach (var (item, _) in index.Overlapping(start, end).Concat(extra.Overlapping(start, end)))
                {
                    var lastLine = SourceRangeIndex.LastLine(item);
                    if (item.Start.Line >= 0 && lastLine < source.Lines.Count)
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
                var evidence = index.Overlapping(range.Start, range.End).OrderBy(entry => entry.Order)
                    .Select(entry => partial.Contains(entry.Order) ? entry.Range with { Hit = CoverageHit.Partial } : entry.Range)
                    .Concat(extra.Overlapping(range.Start, range.End).OrderBy(entry => entry.Order).Select(entry => entry.Range)).ToArray();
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
                            collected?.IsCoverlet == true ? null : index),
                        PathHits = collected is null || evidence.Length == 0 ? []
                            : Raun.Coverage.Coverlet.CoverletBranchEvidence.PathHits(fact.Branch, collected.Modules.Where(module => module.HasFrequencyCounts), collected),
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
                    NotExecutedLines = SourceRangeIndex.MissedLines(range.Start, range.End, evidence),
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
}
