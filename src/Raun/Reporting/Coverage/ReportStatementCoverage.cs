namespace Raun.Reporting.Coverage;

/// <summary>
/// Trace-correlated statement hits from one process, or why there are none. These records are the report's
/// own schema: the capture in a measured process and its file format can change without them.
/// </summary>
/// <param name="Resource">The process, by the name the run knows it by.</param>
/// <param name="Snapshot">What was recorded, or null when nothing was.</param>
/// <param name="Diagnostic">Why the snapshot is missing or incomplete; null when it is complete.</param>
public sealed record ReportStatementResource(string Resource, ReportStatementSnapshot? Snapshot, string? Diagnostic);

public sealed record ReportStatementSnapshot(
    IReadOnlyList<ReportStatementMethod> Methods, IReadOnlyList<ReportStatementHits> Hits, IReadOnlyList<ReportStatementActivity> Activities,
    IReadOnlyList<ReportStatementSource> Sources, IReadOnlyList<string> Diagnostics);

/// <summary>A measured method and the source range of each of its probes.</summary>
public sealed record ReportStatementMethod(Guid Module, int Method, string Assembly, IReadOnlyList<ReportStatementSpan> Spans);

/// <summary>A source range with zero-based lines and columns.</summary>
public sealed record ReportStatementSpan(string Path, int Line, int Column, int EndLine, int EndColumn);

/// <summary>The probes of one method that ran under one activity, as indices into its spans.</summary>
public sealed record ReportStatementHits(Guid Module, int Method, string Trace, string Span, IReadOnlyList<int> Indices);

public sealed record ReportStatementActivity(string Trace, string Span, string Parent, string Name, DateTime Start, double DurationMs);

public sealed record ReportStatementSource(Guid Module, string Path, string Text);
