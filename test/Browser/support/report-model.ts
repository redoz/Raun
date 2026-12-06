// The report model: the JSON that HtmlReportSink embeds in every report and the template renders.
//
// This mirrors src/Raun/Reporting/Html/HtmlReportModel.cs and src/Raun/Reporting/Coverage/ReportCoverage.cs
// as System.Text.Json writes them (camelCase names, enums as numbers). How C# nullability maps here:
//   [JsonIgnore(WhenWritingNull)] or (WhenWritingDefault)  ->  optional property (`name?: T`)
//   a nullable property without that attribute             ->  always present, may be null (`T | null`)
// specs/report-model.spec.ts checks this file against a real sample report, so a field added to or
// removed from the C# model fails a test instead of drifting silently.

export interface ReportModel {
  aborted?: string;
  faults?: string[];
  notRun?: string;
  statementCoverage?: StatementResource[];
  coverage?: ReportCoverage;
  generatedAtUtc: string;
  summary: ReportSummary;
  scenarios: ReportScenario[];
}

export interface ReportSummary {
  passed: number;
  failed: number;
  skipped: number;
  totalMs: number;
}

export interface StatementResource {
  resource: string;
  diagnostic: string | null;
  snapshot: StatementSnapshot | null;
}

export interface StatementSnapshot {
  methods: StatementMethod[];
  hits: StatementHits[];
  activities: RecordedActivity[];
  sources: StatementSource[];
  diagnostics: string[];
}

export interface StatementMethod {
  module: string;
  method: number;
  assembly: string;
  spans: StatementSpan[];
}
export interface StatementSpan {
  path: string;
  line: number;
  column: number;
  endLine: number;
  endColumn: number;
}
export interface StatementHits {
  module: string;
  method: number;
  trace: string;
  span: string;
  indices: number[];
}
export interface RecordedActivity {
  trace: string;
  span: string;
  parent: string;
  name: string;
  start: string;
  durationMs: number;
}
export interface StatementSource {
  module: string;
  path: string;
  text: string;
}

export interface ReportScenario {
  scenarioId: string;
  displayName: string;
  classDisplayName: string | null;
  methodName: string;
  sourceUrl?: string;
  typeSourceUrl?: string;
  startedAtUtc: string;
  durationMs: number;
  status: string;
  steps: ReportStep[];
  resources: ReportResource[];
  links: ReportLink[];
  /** Contended-resource uses as `Type:Mode`; empty when none are declared. */
  uses: string[];
  /** `key=value` tags in declaration order; left out when the scenario has none. */
  tags?: ReportTag[];
  /** Milliseconds admission held the scenario back behind a contended resource; 0 when none. */
  waitedMs: number;
  /** The resource that first refused the scenario; null when it never waited. */
  waitedFor: string | null;
}

export interface ReportStep {
  stepId: string;
  index: number;
  label: string;
  isLifecycle?: boolean;
  isBranchBinding?: boolean;
  isValueMerge?: boolean;
  /** The one array a local bound to an array group holds; drawn as no row of its own. */
  isGroupArray?: boolean;
  phase: string;
  displayName: string;
  titleMessage: ReportMessage | null;
  noteMessages: ReportMessage[];
  logMessages: ReportMessage[];
  status: string;
  offsetMs: number;
  durationMs: number;
  lane: number;
  dependsOn: number[];
  /** Only on control-flow rows, which keep each edge's kind; other rows use dependsOn. */
  dependencies?: ReportDependency[];
  guards?: Guard[];
  arms?: string[];
  groupId: string | null;
  notes: string[];
  effects: ReportEffect[];
  exception: string | null;
  skipReason: string | null;
  traceId: string | null;
  spanId: string | null;
  attachments: ReportAttachment[];
}

/**
 * A branch a step is gated on: it ran only if the condition step at `conditionIndex` selected
 * `arm` (for an `if`, 0 is the body and 1 the `else`; for a `switch`, arm k is section k).
 */
export interface Guard {
  conditionIndex: number;
  arm: number;
}

export interface ReportDependency {
  index: number;
  kind: string;
}

export interface ReportTag {
  key: string;
  value: string;
}

export interface ReportMessage {
  text: string;
  /** The text in pieces; left out when no piece names a resource. */
  parts?: ReportMessagePart[];
  /** Set on the log line that stands for the lines the report leaves out. */
  truncated?: boolean;
}

export interface ReportMessagePart {
  text: string;
  resourceId?: string;
  data?: string;
  dataTruncated?: boolean;
}

export interface ReportAttachment {
  name: string;
  value: string;
}

export interface ReportEffect {
  label?: string;
  resourceId: string | null;
  actionName?: string;
  effect: string;
  type: string;
  key: string;
  offsetMs: number;
  data: string | null;
}

export interface ReportResource {
  label?: string;
  id: string | null;
  qualifiedType: string | null;
  type: string;
  key: string;
  events: ReportResourceEvent[];
}

export interface ReportResourceEvent {
  actionName?: string;
  effect: string;
  offsetMs: number;
  stepId: string;
}

/** One role-named link between two resources. */
export interface ReportLink {
  sourceId: string | null;
  targetId: string | null;
  sourceType: string;
  sourceKey: string;
  targetType: string;
  targetKey: string;
  role: string;
}

// --- Coverage ---------------------------------------------------------------------------------

export interface ReportCoverage {
  status: string;
  branchPaths: ReportCoverageBranchPaths | null;
  categories: ReportCoverageCategory[];
  types: ReportCoverageType[];
  diagnostics: string[];
  projects: ReportCoverageProject[];
}

export interface ReportCoverageProject {
  assembly: string;
  targetFramework: string | null;
  isRoot: boolean;
  isExcluded: boolean;
}

export interface ReportCoverageBranchPaths {
  covered: number;
  total: number;
}

/** The purpose of a branch, as the number System.Text.Json writes for the C# enum. */
export const BranchCategory = {
  ArgumentCheck: 0,
  ErrorHandling: 1,
  NullPropagation: 2,
  Logging: 3,
  Logic: 4,
} as const;
export type BranchCategory = (typeof BranchCategory)[keyof typeof BranchCategory];

export interface ReportCoverageCategory {
  category: BranchCategory | null;
  counts: ReportCoverageCounts;
}

/** Outcome counters; measurable = covered + partial + uncovered. */
export interface ReportCoverageCounts {
  inventory: number;
  covered: number;
  partial: number;
  uncovered: number;
  unknown: number;
}

export interface ReportCoverageType {
  assembly: string;
  name: string;
  namespace: string | null;
  categories: ReportCoverageCategory[];
  methods: ReportCoverageMethod[];
}

export interface ReportCoverageMethod {
  signature: string;
  categories: ReportCoverageCategory[];
  sources: ReportCoverageSource[];
}

export interface ReportCoverageSource {
  path: string;
  startLine: number;
  text: string;
  tokens: ReportCoverageToken[];
  branches: ReportCoverageBranch[];
  notExecutedLines: number[];
  execution: ReportCoverageExecution[];
}

export interface ReportCoverageExecution {
  start: number;
  length: number;
  state: string;
  executionCount?: number;
}

export interface ReportCoverageToken {
  start: number;
  length: number;
  kind: string;
}

/** One classified branch inside a source snippet. */
export interface ReportCoverageBranch {
  start: number;
  length: number;
  category: BranchCategory | null;
  /** `covered`, `partial`, `uncovered` or `unknown`. */
  outcome: string;
  /** Why the evidence gives this outcome; null when it needs no explanation. */
  reason: string | null;
  /** Observed path counters; their order does not imply which arm is which. */
  parts: ReportCoveragePart[];
  pathHits: number[];
}

export interface ReportCoveragePart {
  label: string;
  judgment: string;
  ranges: ReportSourceRange[];
}
export interface ReportSourceRange {
  start: number;
  length: number;
}
