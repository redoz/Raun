using Raun.Coverage.Runtime;
using Raun.Reporting.Coverage;

namespace Raun.Mtp;

/// <summary>From what a process captured to what the report stores.</summary>
internal static class StatementCoverageMapping
{
    public static ReportStatementSnapshot ToReport(this StatementSnapshot snapshot) => new(
        [.. snapshot.Methods.Select(method => new ReportStatementMethod(method.Module, method.Method, method.Assembly,
            [.. method.Spans.Select(span => new ReportStatementSpan(span.Path, span.Line, span.Column, span.EndLine, span.EndColumn))]))],
        [.. snapshot.Hits.Select(hits => new ReportStatementHits(hits.Module, hits.Method, hits.Trace, hits.Span, hits.Indices))],
        [.. snapshot.Activities.Select(activity => new ReportStatementActivity(
            activity.Trace, activity.Span, activity.Parent, activity.Name, activity.Start, activity.DurationMs))],
        [.. snapshot.Sources.Select(source => new ReportStatementSource(source.Module, source.Path, source.Text))],
        snapshot.Diagnostics);
}
