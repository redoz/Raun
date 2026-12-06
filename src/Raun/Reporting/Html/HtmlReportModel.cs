namespace Raun.Reporting.Html;

/// <summary>The full, self-contained report payload embedded into the HTML. All times are
/// pre-reduced to millisecond offsets from each scenario's start so the renderer does no clock math.</summary>
internal sealed record HtmlReportModel
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Raun.Reporting.Coverage.ReportCoverage? Coverage { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Raun.Reporting.Coverage.ReportStatementResource>? StatementCoverage { get; init; }
    public required string GeneratedAtUtc { get; init; }

    /// <summary>Why the run was cut short (the host was terminated), or null for a run that finished.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Aborted { get; init; }

    /// <summary>What failed outside every step, one message each; null when nothing did.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Faults { get; init; }

    /// <summary>How many selected scenarios never started, and why; null when all of them did.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NotRun { get; init; }
    public required ReportSummary Summary { get; init; }
    public required IReadOnlyList<ReportScenario> Scenarios { get; init; }
}

internal sealed record ReportSummary
{
    public required int Passed { get; init; }
    public required int Failed { get; init; }
    public required int Skipped { get; init; }
    public required double TotalMs { get; init; }
}

internal sealed record ReportScenario
{
    public required string ScenarioId { get; init; }
    public required string DisplayName { get; init; }
    public string? ClassDisplayName { get; init; }
    public required string MethodName { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceUrl { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TypeSourceUrl { get; init; }
    public required string StartedAtUtc { get; init; }
    public required double DurationMs { get; init; }
    public required string Status { get; init; }
    public required IReadOnlyList<ReportStep> Steps { get; init; }
    public required IReadOnlyList<ReportResource> Resources { get; init; }
    public required IReadOnlyList<ReportLink> Links { get; init; }

    /// <summary>The scenario's contended-resource uses as <c>Type:Mode</c>; empty when none declared.</summary>
    public IReadOnlyList<string> Uses { get; init; } = [];

    /// <summary>The scenario's <c>key=value</c> tags in declaration order; null (and left out of the
    /// JSON) when it has none, so an untagged report carries nothing extra.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReportTag>? Tags { get; init; }

    /// <summary>Milliseconds admission held the scenario back behind a contended resource; 0 when none.</summary>
    public double WaitedMs { get; init; }

    /// <summary>Name of the resource that first refused the scenario; null when it never waited.</summary>
    public string? WaitedFor { get; init; }
}

internal sealed record ReportStep
{
    public required string StepId { get; init; }
    public required int Index { get; init; }
    public required string Label { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsLifecycle { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsBranchBinding { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsValueMerge { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsGroupArray { get; init; }
    public required string Phase { get; init; }
    public required string DisplayName { get; init; }
    public ReportMessage? TitleMessage { get; init; }
    public IReadOnlyList<ReportMessage> NoteMessages { get; init; } = [];
    public IReadOnlyList<ReportMessage> LogMessages { get; init; } = [];
    public required string Status { get; init; }
    public required double OffsetMs { get; init; }
    public required double DurationMs { get; init; }
    public required int Lane { get; init; }
    public required IReadOnlyList<int> DependsOn { get; init; }
    // Ordinary and legacy rows use DependsOn; special control-flow rows retain each edge kind.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReportDependency>? Dependencies { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Raun.Model.Guard>? Guards { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Arms { get; init; }
    public string? GroupId { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
    public required IReadOnlyList<ReportEffect> Effects { get; init; }
    public string? Exception { get; init; }
    public string? SkipReason { get; init; }

    /// <summary>W3C trace id of the step's span when a trace listener was subscribed; null otherwise.</summary>
    public string? TraceId { get; init; }

    /// <summary>Span id of the step's span when one was recorded; null otherwise.</summary>
    public string? SpanId { get; init; }

    /// <summary>Text attachments the step recorded via <c>ctx.AddAttachment</c>, by name.</summary>
    public IReadOnlyList<ReportAttachment> Attachments { get; init; } = [];
}

internal sealed record ReportDependency(int Index, string Kind);

internal sealed record ReportTag(string Key, string Value);

internal sealed record ReportMessage
{
    public required string Text { get; init; }

    /// <summary>The text in pieces; null (and left out of the JSON) when no piece names a resource.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReportMessagePart>? Parts { get; init; }

    /// <summary>Set on the line that stands for the part of a log the report leaves out.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Truncated { get; init; }
}

internal sealed record ReportMessagePart
{
    public required string Text { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ResourceId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Data { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DataTruncated { get; init; }
}

internal sealed record ReportAttachment
{
    public required string Name { get; init; }
    public required string Value { get; init; }
}

internal sealed record ReportEffect
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }
    public string? ResourceId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ActionName { get; init; }
    public required string Effect { get; init; }
    public required string Type { get; init; }
    public required string Key { get; init; }
    public required double OffsetMs { get; init; }
    public string? Data { get; init; }
}

internal sealed record ReportResource
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }
    public string? Id { get; init; }
    public string? QualifiedType { get; init; }
    public required string Type { get; init; }
    public required string Key { get; init; }
    public required IReadOnlyList<ReportResourceEvent> Events { get; init; }
}

internal sealed record ReportResourceEvent
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ActionName { get; init; }
    public required string Effect { get; init; }
    public required double OffsetMs { get; init; }
    public required string StepId { get; init; }
}

/// <summary>One role-named link with scoped source and target identities.</summary>
internal sealed record ReportLink
{
    public string? SourceId { get; init; }
    public string? TargetId { get; init; }
    public required string SourceType { get; init; }
    public required string SourceKey { get; init; }
    public required string TargetType { get; init; }
    public required string TargetKey { get; init; }
    public required string Role { get; init; }
}
