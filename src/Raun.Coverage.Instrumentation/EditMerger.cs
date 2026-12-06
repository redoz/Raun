using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

/// <summary>
/// Decides which proposed edits are applied, and in what order. The precedence:
/// <list type="number">
/// <item>A restructured statement wins over everything inside it. Of two that nest, the outer one wins. It renders
/// the operator probes of its own expressions.</item>
/// <item>Operator probes apply where they touch no restructured statement.</item>
/// <item>A wrap applies where neither of its insertions falls inside a replacement.</item>
/// </list>
/// </summary>
internal static class EditMerger
{
    public static (IReadOnlyList<TextChange> Changes, IReadOnlyList<ProbeMember> Members) Merge(IEnumerable<SourceEdit> proposed)
    {
        var edits = proposed.ToArray();
        var applied = new List<SourceEdit>();
        foreach (var kind in new[] { EditKind.Restructure, EditKind.Operators })
        {
            foreach (var edit in edits.Where(e => e.Kind == kind).OrderBy(e => e.Span.Start).ThenByDescending(e => e.Span.End))
            {
                if (!applied.Any(a => a.Span.OverlapsWith(edit.Span))) { applied.Add(edit); }
            }
        }
        var replaced = applied.Select(e => e.Span).ToArray();
        // Nested statements can end at the same position. The inner one has to close first.
        applied.AddRange(edits.Where(e => e.Kind == EditKind.Wrap)
            .Where(e => !e.Changes.Any(c => replaced.Any(r => r.Start < c.Span.Start && c.Span.Start < r.End)))
            .OrderByDescending(e => e.Span.Start));
        // At one position an insertion precedes a replacement. The sort is stable, so the order above holds.
        return (applied.SelectMany(e => e.Changes).OrderBy(c => c.Span.Start).ThenBy(c => c.Span.End).ToArray(),
            applied.SelectMany(e => e.Members).DistinctBy(m => m.Name).OrderBy(m => m.Name, StringComparer.Ordinal).ToArray());
    }
}
