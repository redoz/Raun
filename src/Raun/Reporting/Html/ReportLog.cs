using System.Globalization;
using Raun.Model;

namespace Raun.Reporting.Html;

/// <summary>
/// Bounds how much of one step's log goes into the report. A step that logs in a loop can write more
/// than a browser can open; its beginning and its end are what a reader looks for.
/// </summary>
/// <param name="Beginning">The lines before the gap, or the whole log when nothing is left out.</param>
/// <param name="Omitted">What the report says in place of the gap; null when nothing is left out.</param>
/// <param name="End">The lines after the gap.</param>
internal sealed record ReportLog(IReadOnlyList<LogEntry> Beginning, string? Omitted, IReadOnlyList<LogEntry> End)
{
    /// <summary>Characters kept at each end: together some 5,000 lines of 100 characters.</summary>
    private const int EndLimit = 256 * 1024;

    /// <summary>What a line costs besides its text, so a flood of empty lines is bounded too.</summary>
    private const int LineOverhead = 16;

    public static ReportLog Limit(IReadOnlyList<LogEntry> entries)
    {
        if (entries.Sum(Size) <= 2 * EndLimit) { return new(entries, null, []); }

        var beginning = new List<LogEntry>();
        var first = 0;
        long room = EndLimit;
        for (; Size(entries[first]) <= room; first++)
        {
            room -= Size(entries[first]);
            beginning.Add(entries[first]);
        }

        // The line that does not fit is cut, so one enormous line also keeps its beginning and end.
        var opening = Text(entries[first]);
        var cut = Boundary(opening, (int)Math.Min(room, opening.Length));
        beginning.Add(new LogEntry(entries[first].Elapsed, opening[..cut]));

        var end = new List<LogEntry>();
        var last = entries.Count - 1;
        room = EndLimit;
        for (; last > first && Size(entries[last]) <= room; last--)
        {
            room -= Size(entries[last]);
            end.Add(entries[last]);
        }

        var closing = last == first ? opening[cut..] : Text(entries[last]);
        end.Add(new LogEntry(entries[last].Elapsed, closing[Boundary(closing, (int)Math.Max(0, closing.Length - room))..]));
        end.Reverse();

        var lines = Math.Max(0, last - first - 1);
        var characters = entries.Sum(Characters) - beginning.Sum(Characters) - end.Sum(Characters);
        var omitted = lines == 0
            ? string.Create(CultureInfo.InvariantCulture, $"Truncated: {characters:N0} characters left out of this report")
            : string.Create(CultureInfo.InvariantCulture, $"Truncated: {lines:N0} log lines ({characters:N0} characters) left out of this report");
        return new(beginning, omitted, end);
    }

    private static string Text(LogEntry entry) => entry.Content?.Text ?? string.Empty;

    private static long Size(LogEntry entry) => Characters(entry) + LineOverhead;

    /// <summary>The line's text and the resource data it carries into the report.</summary>
    private static long Characters(LogEntry entry)
        => entry.Content is { } content
            ? content.Text.Length + content.Parts.Sum(part => (long)((part.Snapshot ?? part.Data)?.Length ?? 0))
            : 0;

    /// <summary>The cut at or just before <paramref name="index"/> that does not split a surrogate pair.</summary>
    private static int Boundary(string text, int index)
        => index > 0 && index < text.Length && char.IsSurrogatePair(text[index - 1], text[index]) ? index - 1 : index;
}
