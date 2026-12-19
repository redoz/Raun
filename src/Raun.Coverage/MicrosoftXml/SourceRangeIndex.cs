using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.MicrosoftXml;

/// <summary>File-wide collector measurements shared by all method previews.</summary>
internal sealed class SourceRangeIndex
{
    private readonly (CoverageRange Range, int Order)[] ordered;
    private readonly int[] last;
    private readonly ILookup<(LinePosition, LinePosition), CoverageRange> exact;

    public SourceRangeIndex(CoverageRange[] ranges)
    {
        exact = ranges.ToLookup(item => (item.Start, item.End));
        ordered = ranges.Select((item, index) => (Range: item, Order: index)).OrderBy(item => item.Range.Start.Line).ToArray();
        last = new int[ordered.Length];
        for (var i = 0; i < ordered.Length; i++)
        {
            last[i] = Math.Max(i == 0 ? -1 : last[i - 1], LastLine(ordered[i].Range));
        }
    }

    public static int LastLine(CoverageRange item) => item.End.Character == 0 ? item.End.Line - 1 : item.End.Line;

    public bool? ExactHit(FileLinePositionSpan span)
        => CoverageResolver.ExactHit(span, exact[(span.StartLinePosition, span.EndLinePosition)]);

    public IEnumerable<(CoverageRange Range, int Order)> Overlapping(int start, int end)
    {
        // Prefix maxima include long measurements starting before the window.
        var low = 0;
        var high = last.Length;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (last[mid] < start) low = mid + 1;
            else high = mid;
        }
        for (var i = low; i < ordered.Length && ordered[i].Range.Start.Line <= end; i++)
        {
            if (LastLine(ordered[i].Range) >= start) yield return ordered[i];
        }
    }

    public static int[] MissedLines(int start, int end, CoverageRange[] ranges)
    {
        var changes = new (int Total, int Reached)[end - start + 2];
        foreach (var item in ranges)
        {
            var first = Math.Max(item.Start.Line, start) - start;
            var after = Math.Min(LastLine(item), end) - start + 1;
            if (after <= first) continue;
            changes[first].Total++;
            changes[after].Total--;
            if (item.Hit == CoverageHit.No) continue;
            changes[first].Reached++;
            changes[after].Reached--;
        }
        var missed = new List<int>();
        var total = 0;
        var reached = 0;
        for (var line = start; line <= end; line++)
        {
            total += changes[line - start].Total;
            reached += changes[line - start].Reached;
            if (total > 0 && reached == 0) missed.Add(line + 1);
        }
        return missed.ToArray();
    }
}
