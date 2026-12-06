// Unit tests for the report's views other than the step list: the coverage vocabulary, ranking and
// branch flow, the coverage tree and its source pane, the run header, the view tabs and the tests
// list.
//
// The code under test is the report template's own JavaScript. `loadTemplateSlices` (support/
// report-template.ts) runs COVERAGE_VIEW_SLICES against the fake DOM in support/fake-dom.ts;
// coverageViewGlobals stands in for the few report helpers those slices call but do not define.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { FakeDocument, descendantsOf, el, svgEl, type FakeElement } from './support/fake-dom.ts';
import { loadTemplateSlices, template } from './support/report-template.ts';
import {
  BranchCategory,
  type ReportCoverage,
  type ReportCoverageBranch,
  type ReportCoverageCategory,
  type ReportCoverageCounts,
  type ReportCoverageMethod,
  type ReportCoverageSource,
  type ReportCoverageType,
  type ReportModel,
  type ReportScenario,
  type ReportSummary,
} from '../support/report-model.ts';

// The template code these tests run, in this order.
const COVERAGE_VIEW_SLICES = [
  // `shortName` and grouping scenarios by class, used by the tests list.
  { from: '    const shortName =', to: '    const collapsedGroups =' },
  // The report views: notes, coverage, the run header, the view tabs, the tests list.
  { from: 'function stepNotesHtml', to: 'function renderAll' },
];

// ---- what the tests feed the slices ----

/**
 * Counters as reports wrote them before the four outcomes (covered, partial, uncovered, unknown).
 * The current model never has them; tests use them on purpose to check that old reports render
 * without broken numbers.
 */
interface OldFormatCounts {
  inventory?: number;
  decisionMeasurable: number;
  complete: number;
  notReached?: number;
  exercised?: number;
}

/** A category whose counters are current or old-format. */
interface AnyCategory {
  category: BranchCategory | null;
  counts: ReportCoverageCounts | OldFormatCounts;
}

/** Coverage whose run and type categories may hold old-format counters. */
type AnyCoverage = Omit<ReportCoverage, 'categories' | 'types'> & {
  categories: readonly AnyCategory[];
  types: readonly (Omit<ReportCoverageType, 'categories'> & { categories: readonly AnyCategory[] })[];
};

/**
 * A branch with no outcome at all. The model always has one; one test leaves it out on purpose to
 * check that the report reads an outcome it does not know as "can't tell".
 */
type BranchWithoutOutcome = Omit<ReportCoverageBranch, 'outcome'> & { outcome: undefined };

/** A source snippet whose branches may include one without an outcome. */
type AnySource = Omit<ReportCoverageSource, 'branches'> & {
  branches: readonly (ReportCoverageBranch | BranchWithoutOutcome)[];
};

/** A run as the run header reads it: its coverage may hold old-format counters. */
type RunHeaderModel = Omit<ReportModel, 'coverage'> & { coverage?: AnyCoverage };

/** Anything the report ranks: an assembly, namespace, type or method, by its categories. */
interface Ranked {
  categories: readonly AnyCategory[];
}

// ---- what the slices give back ----

interface CoverageRank {
  family: string;
  priority: number;
  fraction: number | null;
  missing: number;
  unknown: number;
}

interface CoverageSegment {
  key: string;
  count: number;
  label: string;
}

interface CoverageLabel {
  key: string;
  text: string;
  explanation: string;
}

/** A row of the coverage tree. */
interface HierarchyNode {
  level: string;
  name: string;
  categories: ReportCoverageCategory[];
  children: HierarchyNode[];
}

interface FlowNode {
  id: string;
  label: string;
  count: number;
  column: number;
  key: string | number | null;
}

interface FlowLink {
  from: string;
  to: string;
  count: number;
  key: string;
}

/** The band a reader picked in the branch flow: `from` is `kind:<category>`, `key` the outcome. */
interface BandSelection {
  from: string;
  key: string;
}

/** One view of the report, for buildReportViews. */
interface ReportView {
  key: string;
  label: string;
  build: () => FakeElement;
}

/**
 * What these tests use from the slices, as the template's untyped JavaScript defines it (see
 * support/report-template.ts). Nothing checks this against the template; a test that calls a
 * function the template no longer has fails at the call.
 */
interface CoverageViewScript {
  statementScenario(owner: {
    test: { scenarioId: string; steps: StatementStep[]; status: string };
    name: string;
    steps: Set<StatementStep>;
  }): FakeElement;
  statementCount: (statement: { minimum: number } | null, hits: string[], count: number | null) => string;
  statementHeading(
    statement: { tests: never[]; unattributed: boolean; partial: boolean },
    hits: string[],
    part: null,
  ): string;
  coverageRank: (item: Ranked, category: BranchCategory) => CoverageRank;
  coverageCompare: (a: Ranked, b: Ranked, category: BranchCategory) => number;
  coverageSegments: (counts: ReportCoverageCounts | OldFormatCounts) => CoverageSegment[];
  coverageLabels: (counts: ReportCoverageCounts | OldFormatCounts) => CoverageLabel[];
  coverageHierarchy(types: readonly ReportCoverageType[]): HierarchyNode;
  coverageFlow(categories: readonly ReportCoverageCategory[]): { nodes: FlowNode[]; links: FlowLink[] };
  buildCoverageSource(
    sources: readonly AnySource[],
    selection: BandSelection | null,
    statements?: () => Map<number, { start: number; end: number; title: string; hit: boolean }[]>,
  ): FakeElement;
  buildCoverageReport(coverage: AnyCoverage): FakeElement;
  buildRunHeader(run: RunHeaderModel): FakeElement;
  buildReportViews(
    views: readonly ReportView[],
    tabHost: FakeElement,
    onChange: (key: string) => void,
    initial: string,
  ): FakeElement;
  buildTestsReport(run: Pick<ReportModel, 'scenarios'>, render: (scenario: ReportScenario) => FakeElement): FakeElement;
  buildScenarioOutcomes(
    scenarios: readonly Pick<ReportScenario, 'status'>[],
    selected: string,
    onSelect: (key: string) => void,
  ): FakeElement;
  /** Left out (undefined) when a step has no notes. */
  stepNotesHtml(notes: readonly string[] | undefined): string;
  exposed: {
    COVERAGE_OUTCOMES: { key: string; label: string }[];
    COVERAGE_REASONS: Record<string, string>;
  };
}

/** The browser and report globals that the slices use but do not define. */
function coverageViewGlobals(): object {
  return {
    document: new FakeDocument(),
    el,
    svgEl,
    // A stand-in for the report's `esc`; unlike the real one it leaves apostrophes alone.
    esc: (value: unknown) =>
      String(value).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;'),
    fmtDur: (ms: number) => `${(ms / 1000).toFixed(2)} s`,
    fmtGen: (iso: string) => iso.replace('T', ' ').replace('Z', ' UTC'),
  };
}

// Trust boundary: the context holds what the untyped template code defined; CoverageViewScript
// says what these tests expect there.
const reportScript = loadTemplateSlices({
  globals: coverageViewGlobals(),
  slices: COVERAGE_VIEW_SLICES,
  expose: ['COVERAGE_OUTCOMES', 'COVERAGE_REASONS'],
}) as CoverageViewScript;
const { coverageRank, coverageCompare, coverageSegments, coverageLabels } = reportScript;
const { COVERAGE_OUTCOMES, COVERAGE_REASONS } = reportScript.exposed;

test('execution frequency distinguishes counters, hit flags and unmeasured paths', () => {
  const count = reportScript.statementCount;
  assert.equal(count({ minimum: 2 }, ['executed'], 9), '9 executions');
  assert.equal(count({ minimum: 2 }, ['executed'], null), 'At least 2 executions');
  assert.equal(count(null, ['executed'], null), 'At least 1 execution');
  assert.equal(count(null, ['missed'], null), '0 executions');
  assert.equal(count(null, ['partial'], null), 'Count not measured');
});

test('aggregate execution remains visible without scenario attribution', () => {
  const statement = { tests: [], unattributed: false, partial: false };
  const heading = (hits: string[]) => reportScript.statementHeading(statement, hits, null);
  assert.match(heading(['executed']), /^Executed/);
  assert.match(heading(['partial']), /^Partly executed range/);
  assert.equal(heading([]), 'No scenario attribution');
  assert.equal(heading(['missed']), 'No recorded hits');
});

test('gutter distinguishes mixed, executed, missed and unmeasured lines', () => {
  const fixture = source({
    path: 'A.cs',
    startLine: 1,
    text: 'A(); B();\nC();\nD();\n// note',
    execution: [
      { start: 0, length: 4, state: 'executed' },
      { start: 5, length: 4, state: 'missed' },
      { start: 10, length: 4, state: 'executed' },
      { start: 15, length: 4, state: 'missed' },
    ],
  });
  assert.deepEqual(
    sourceLines([fixture]).map((n) => n.getAttribute('data-execution')),
    ['mixed', 'executed', 'missed', null],
  );
});

test('a condition observed only true has a split gutter even though its statement ran', () => {
  const fixture = source({
    path: 'A.cs',
    startLine: 1,
    text: 'if (ok)\n  Run();',
    execution: [
      { start: 4, length: 2, state: 'executed' },
      { start: 10, length: 6, state: 'executed' },
    ],
    branches: [
      branch({
        start: 0,
        length: 16,
        outcome: 'partial',
        category: LOGIC,
        reason: 'condition-true',
        parts: [{ label: 'Condition', judgment: 'True only', ranges: [{ start: 4, length: 2 }] }],
      }),
    ],
  });
  const [condition, body] = sourceLines([fixture]);
  assert.equal(condition.querySelector('.coverage-source-number')?.getAttribute('data-partial-range'), '');
  assert.equal(body.querySelector('.coverage-source-number')?.getAttribute('data-partial-range'), null);
  assert.equal(body.getAttribute('data-execution'), 'executed');
});

test('overlapping method excerpts retain both branches and show shared lines once', () => {
  const categories = logic({ inventory: 1, covered: 1 });
  const methods = ['First', 'Second'].map((name, i) => {
    const start = i * 6;
    const part = { label: name, judgment: 'Taken', ranges: [{ start, length: 4 }] };
    const excerpt = source({
      path: 'A.cs',
      startLine: 10 + i,
      text: i ? 'B();\r\nC();' : 'A();\r\nB();',
      branches: [branch({ start, length: 4, outcome: 'covered', category: LOGIC, parts: [part] })],
    });
    return method(name + '()', categories, [excerpt]);
  });
  const nodes = descendantsOf(singleTypeView(categories, methods));
  assert.deepEqual(nodes.map((n) => n.getAttribute('data-source-line')).filter(Boolean), ['10', '11', '12']);
  assert.deepEqual(
    nodes.filter((n) => n.getAttribute('data-coverage-part')).map((n) => n.textContent),
    ['A();', 'C();'],
  );
});

test('shared branch explanations do not repeat on a source line', () => {
  const first = branch({ start: 0, length: 1, category: LOGIC, outcome: 'unknown', reason: 'shared-range' });
  const [line] = sourceLines([
    source({ path: 'Api.cs', startLine: 1, text: 'a && b', branches: [first, { ...first, start: 5 }] }),
  ]);
  assert.equal(line.title.split('Several branches').length, 2);
});

test('statement attribution follows columns within a classified excerpt', () => {
  const fixture = source({
    path: 'Api.cs',
    startLine: 8,
    text: 'first(); second();',
    branches: [branch({ start: 0, length: 7, outcome: 'covered', category: LOGIC })],
  });
  const statements = new Map([
    [
      7,
      [
        { start: 0, end: 8, title: 'Hit by:\nAdmin', hit: true },
        { start: 9, end: 18, title: 'Hit by:\nPatient', hit: true },
      ],
    ],
  ]);
  const nodes = descendantsOf(reportScript.buildCoverageSource([fixture], null, () => statements));
  const label = (text: string) =>
    required(
      nodes.find((n) => n.textContent === text),
      text,
    ).getAttribute('aria-label') ?? '';
  assert.match(label('first()'), /Admin/);
  assert.doesNotMatch(label('first()'), /Patient/);
  assert.match(label('second();'), /Patient/);
  assert.ok(firstWithClass(nodes, 'coverage-branch-match'));
});

const OUTCOME_KEYS = ['covered', 'partial', 'uncovered', 'unknown'];

type StatementStep = Pick<ReportScenario['steps'][number], 'displayName' | 'status' | 'isValueMerge'>;

test('statement scenario shows status and groups omitted visible steps', () => {
  const steps = ['Setup', 'Read', 'Read', 'internal', 'Wait', 'Write', 'Teardown'].map((displayName, i) => ({
    displayName,
    status: i === 5 ? 'failed' : 'passed',
    isValueMerge: i === 3,
  }));
  const row = reportScript.statementScenario({
    test: { scenarioId: 's', steps, status: 'failed' },
    name: 'Booking',
    steps: new Set([steps[2], steps[5]]),
  });
  const nodes = descendantsOf(row);
  assert.deepEqual(
    withClass(nodes, 'statement-gap').map((n) => n.textContent),
    ['2 steps omitted', '1 step omitted', '1 step omitted'],
  );
  assert.deepEqual(
    nodes.filter((n) => n.classList.contains('scenario-status')).map((n) => n.getAttribute('aria-label')),
    ['failed', 'passed', 'failed'],
  );
  assert.equal(nodes.filter((n) => n.textContent === 'Read').length, 1);
});

// Branch categories, as the report numbers them.
const ARGUMENT_CHECKS = BranchCategory.ArgumentCheck;
const ERROR_HANDLING = BranchCategory.ErrorHandling;
const LOGIC = BranchCategory.Logic;

/** Arrays built inside the vm context have that realm's prototypes; copy them before deepEqual. */
const local = <T>(value: T): T => structuredClone(value);

/** `value`, which the test needs to be there; throws a clear error when it is not. */
function required<T>(value: T | null | undefined, what: string): T {
  if (value === null || value === undefined) throw new Error(`Expected ${what}, found none.`);
  return value;
}

/** Every piece of text a reader or a screen reader could get from these nodes, joined. */
function visibleText(nodes: FakeElement[]): string {
  return nodes
    .flatMap((node) => [node.textContent, node.title, node.attributes.title, node.attributes['aria-label']])
    .filter((value) => value !== undefined)
    .join(' ');
}

const hasClass = (node: FakeElement, name: string): boolean => node.className.split(' ').includes(name);
const withClass = (nodes: FakeElement[], className: string): FakeElement[] =>
  nodes.filter((node) => node.className === className);
const firstWithClass = (nodes: FakeElement[], className: string): FakeElement =>
  required(
    nodes.find((node) => node.className === className),
    `an element of class "${className}"`,
  );

// ---- test data: well-formed coverage, with every field the model has ----

/** Outcome counters; the ones not given are 0. */
const counts = (given: Partial<ReportCoverageCounts>): ReportCoverageCounts => ({
  inventory: 0,
  covered: 0,
  partial: 0,
  uncovered: 0,
  unknown: 0,
  ...given,
});

/** A ranked item (assembly, type or method) with one branch category. */
const item = (name: string, given: Partial<ReportCoverageCounts>, category: BranchCategory = LOGIC) => ({
  name,
  categories: [{ category, counts: counts(given) }],
});
/** The categories list of something that has only logic branches. */
const logic = (given: Partial<ReportCoverageCounts>): ReportCoverageCategory[] => [
  { category: LOGIC, counts: counts(given) },
];

/** A classified branch; no reason and no recorded paths unless given. */
const branch = (
  fields: Omit<ReportCoverageBranch, 'reason' | 'pathHits' | 'parts'> & Partial<ReportCoverageBranch>,
) => ({
  reason: null,
  pathHits: [],
  parts: [],
  ...fields,
});

/** A source snippet; no tokens, branches or execution data unless given. */
const source = (
  fields: Pick<ReportCoverageSource, 'path' | 'startLine' | 'text'> & Partial<ReportCoverageSource>,
): ReportCoverageSource => ({ tokens: [], branches: [], notExecutedLines: [], execution: [], ...fields });

/** A method; no source unless given. */
const method = (
  signature: string,
  categories: ReportCoverageCategory[],
  sources: ReportCoverageSource[] = [],
): ReportCoverageMethod => ({ signature, categories, sources });

/** Available coverage with no branch path counts, types or diagnostics unless given. */
const coverage = (fields: Pick<ReportCoverage, 'categories'> & Partial<ReportCoverage>): ReportCoverage => ({
  status: 'available',
  branchPaths: null,
  types: [],
  diagnostics: [],
  projects: [],
  ...fields,
});

/** A run without scenarios, for the run header. */
const runWith = (summary: ReportSummary, generatedAtUtc: string, runCoverage?: AnyCoverage): RunHeaderModel => ({
  summary,
  generatedAtUtc,
  scenarios: [],
  ...(runCoverage ? { coverage: runCoverage } : {}),
});

/** The source line rows of a source pane, in order. */
function sourceLines(sources: AnySource[], selection: BandSelection | null = null): FakeElement[] {
  return descendantsOf(reportScript.buildCoverageSource(sources, selection)).filter(
    (node) => node.attributes['data-source-line'],
  );
}

/** The text of the syntax spans inside `node` (the code it shows). */
function codeText(node: FakeElement): string {
  return withSyntaxClass(descendantsOf(node))
    .map((child) => child.textContent)
    .join('');
}

const withSyntaxClass = (nodes: FakeElement[]): FakeElement[] =>
  nodes.filter((node) => node.className.startsWith('coverage-syntax-'));

// ---- the coverage tree ----

/**
 * A coverage report with two assemblies. Zeta.Z.Billing has argument checks and two methods without
 * source; Alpha.A.Worker is fully covered and has one method with source.
 */
function treeView(): FakeElement {
  const billing: ReportCoverageType = {
    assembly: 'Zeta',
    namespace: 'Z',
    name: 'Z.Billing',
    categories: [
      { category: ARGUMENT_CHECKS, counts: counts({ inventory: 3, covered: 1, uncovered: 2 }) },
      ...logic({ inventory: 7, partial: 1, uncovered: 5, unknown: 1 }),
    ],
    methods: [
      method('Z.Billing.Refund()', logic({ inventory: 3, partial: 1, uncovered: 1, unknown: 1 })),
      method('Z.Billing.Charge()', logic({ inventory: 4, uncovered: 4 })),
    ],
  };
  const runSource = source({ path: 'src/Worker.cs', startLine: 3, text: 'if (x) Run();' });
  const worker: ReportCoverageType = {
    assembly: 'Alpha',
    namespace: 'A',
    name: 'A.Worker',
    categories: logic({ inventory: 2, covered: 2 }),
    methods: [method('A.Worker.Run(int)', logic({ inventory: 2, covered: 2 }), [runSource])],
  };
  return reportScript.buildCoverageReport(
    coverage({
      categories: logic({ inventory: 9, covered: 2, partial: 1, uncovered: 5, unknown: 1 }),
      types: [billing, worker],
    }),
  );
}

/** A coverage report of one type N.C in assembly Api with the given methods. */
function singleTypeView(categories: AnyCategory[], methods: ReportCoverageMethod[]): FakeElement {
  return reportScript.buildCoverageReport({
    ...coverage({ categories: [] }),
    categories,
    types: [{ assembly: 'Api', namespace: 'N', name: 'N.C', categories, methods }],
  });
}

/** The visible tree rows, top to bottom. */
const treeRows = (view: FakeElement): FakeElement[] =>
  descendantsOf(view).filter((node) => node.attributes.role === 'row' && hasClass(node, 'coverage-row'));
const rowName = (row: FakeElement): string => firstWithClass(descendantsOf(row), 'coverage-row-name').textContent;
const rowNamed = (view: FakeElement, name: string): FakeElement =>
  required(
    treeRows(view).find((row) => rowName(row) === name),
    `a tree row named "${name}"`,
  );
const visibleRowNames = (view: FakeElement): string[] => treeRows(view).map(rowName);
const selectedName = (view: FakeElement): string =>
  rowName(
    required(
      treeRows(view).find((row) => row.attributes['aria-selected'] === 'true'),
      'a selected row',
    ),
  );
/** The name shown at the top of the detail pane. */
const detailName = (view: FakeElement): string =>
  firstWithClass(descendantsOf(view), 'coverage-preview-name').textContent;

/** Clicks the expand/collapse marker of each named row, in order. */
function toggleRows(view: FakeElement, ...names: string[]): void {
  for (const name of names) firstWithClass(descendantsOf(rowNamed(view, name)), 'coverage-toggle').dispatch('click');
}

const select = (view: FakeElement, name: string): void => {
  rowNamed(view, name).dispatch('click');
};
const press = (row: FakeElement, key: string): void => {
  row.dispatch('keydown', { key });
};

/** The band in the branch flow whose label starts with `label`, e.g. 'Logic → Not covered'. */
function band(view: FakeElement, label: string): FakeElement {
  return required(
    descendantsOf(view).find((node) => node.tag === 'path' && node.attributes['aria-label']?.startsWith(label)),
    `a flow band labelled "${label}"`,
  );
}

function clearFilter(view: FakeElement): void {
  required(
    descendantsOf(view).find((node) => node.tag === 'button' && node.textContent === 'Clear filter'),
    'the Clear filter button',
  ).dispatch('click');
}

const snippetChoices = (view: FakeElement): string[] =>
  withClass(descendantsOf(view), 'coverage-snippet-choice').map((node) => node.textContent);

// ---- the run header ----

const GENERATED_AT = '2026-10-11T11:36:52Z';
const nodeTexts = (nodes: FakeElement[]): string => nodes.map((node) => node.textContent).join(' ');

// ---- the outcome vocabulary and ranking ----

test('the four coverage outcomes are one shared, ordered vocabulary with an explanation per reason', () => {
  assert.deepEqual(local(COVERAGE_OUTCOMES.map((outcome) => outcome.key)), OUTCOME_KEYS);
  const labels = local(COVERAGE_OUTCOMES.map((outcome) => outcome.label));
  assert.deepEqual(labels, ['Covered', 'Partly covered', 'Not covered', "Can't tell"]);
  const reasons = Object.keys(COVERAGE_REASONS).sort();
  assert.deepEqual(reasons, [
    'condition-false',
    'condition-true',
    'expression',
    'fallback-used',
    'filter',
    'helper-returned',
    'helper-threw',
    'library',
    'rhs-bypassed',
    'rhs-entered',
    'shared-range',
    'unresolved',
    'untriggered',
    'value-present',
  ]);
  assert.equal(
    COVERAGE_REASONS.filter,
    'The exception filter ran. Its true and false outcomes cannot be determined from this coverage data.',
  );
  assert.equal(
    COVERAGE_REASONS['shared-range'],
    'Several branches share this source range, so partial execution cannot be attributed to this one.',
  );
  assert.match(COVERAGE_REASONS.expression, /\?\?, \?\. and &&/);
  assert.match(COVERAGE_REASONS.library, /\.NET library/);
  assert.match(COVERAGE_REASONS.unresolved, /^Execution data can exist/);
});

test('ranking scores covered over measurable and leaves unknown out of the fraction', () => {
  const rank = coverageRank(
    item('Finance', { inventory: 100, covered: 1, partial: 4, uncovered: 5, unknown: 90 }),
    LOGIC,
  );
  assert.equal(rank.fraction, 0.1);
  assert.equal(rank.missing, 9);
  assert.equal(rank.unknown, 90);
});

test('every branch kind ranks by the same outcomes', () => {
  const row = item('Checks', { inventory: 4, covered: 3, uncovered: 1 }, ARGUMENT_CHECKS);
  assert.equal(coverageRank(row, ARGUMENT_CHECKS).fraction, 0.75);
});

test('worst comes first and fully unknown rows are unverified, not scored as perfect or missed', () => {
  const rows = [
    item('Best', { inventory: 10, covered: 10 }),
    item('Unknown', { inventory: 10, unknown: 10 }),
    item('Worst', { inventory: 10, uncovered: 10 }),
  ];
  rows.sort((a, b) => coverageCompare(a, b, LOGIC));
  assert.deepEqual(
    rows.map((row) => row.name),
    ['Worst', 'Best', 'Unknown'],
  );
  assert.equal(coverageRank(rows[2], LOGIC).family, 'unverified');
  assert.equal(coverageRank(rows[2], LOGIC).fraction, null);
});

test('equal coverage puts more missing branches first, then sorts names deterministically', () => {
  const small = item('Small', { inventory: 2, covered: 1, uncovered: 1 });
  const large = item('Large', { inventory: 20, covered: 10, partial: 4, uncovered: 6 });
  assert.ok(coverageCompare(large, small, LOGIC) < 0);
  const rows = [
    item('Beta', { inventory: 2, covered: 1, partial: 1 }),
    item('Alpha', { inventory: 2, covered: 1, uncovered: 1 }),
  ];
  rows.sort((x, y) => coverageCompare(x, y, LOGIC));
  assert.deepEqual(
    rows.map((row) => row.name),
    ['Alpha', 'Beta'],
  );
});

test('segments are the four outcomes in order with zero counts omitted', () => {
  const segments = coverageSegments(counts({ inventory: 9, covered: 2, partial: 0, uncovered: 3, unknown: 4 }));
  assert.deepEqual(local(segments.map((segment) => segment.key)), ['covered', 'uncovered', 'unknown']);
  assert.deepEqual(local(segments.map((segment) => segment.count)), [2, 3, 4]);
  const partialOnly = coverageSegments(counts({ inventory: 1, partial: 1 }));
  assert.deepEqual(local(partialOnly.map((segment) => segment.key)), ['partial']);
});

test('labels count covered of measurable and each other outcome', () => {
  const texts = (given: Partial<ReportCoverageCounts>): string[] =>
    local(coverageLabels(counts(given)).map((label) => label.text));
  assert.deepEqual(texts({ inventory: 10, covered: 2, partial: 1, uncovered: 3, unknown: 4 }), [
    '2 of 6 covered',
    '1 partly covered',
    '3 not covered',
    "4 can't tell",
  ]);
  assert.deepEqual(texts({ inventory: 2, unknown: 2 }), ["2 can't tell"]);
  assert.ok(required(coverageLabels(counts({ inventory: 2, unknown: 2 }))[0], 'a label').explanation.length > 0);
});

// ---- outcomes and reasons on source lines ----

test('a check whose rejection never ran explains it from its reason, whatever its category', () => {
  const lines = sourceLines([
    source({
      path: 'C.cs',
      startLine: 1,
      text: 'if (s is null) throw new E();\nif (s.Length > 9) throw new IOException();\nif (a && b) A();',
      branches: [
        branch({ start: 0, length: 29, category: ARGUMENT_CHECKS, outcome: 'partial', reason: 'untriggered' }),
        branch({ start: 30, length: 41, category: ERROR_HANDLING, outcome: 'partial', reason: 'untriggered' }),
        branch({ start: 72, length: 16, category: ARGUMENT_CHECKS, outcome: 'partial', reason: null }),
      ],
    }),
  ]);
  assert.match(lines[0].title, /^Argument checks → Partly covered: .*throw never ran/);
  assert.match(lines[1].title, /^Error handling → Partly covered: .*throw never ran/);
  assert.equal(lines[2].title, 'Argument checks → Partly covered');
  const label = coverageLabels(counts({ inventory: 2, covered: 1, partial: 1 })).find(
    (candidate) => candidate.key === 'partial',
  );
  assert.ok(label);
  assert.doesNotMatch(label.explanation, /invalid argument/);
});

test("an outcome the report does not know reads as can't tell", () => {
  const known = branch({ start: 0, length: 11, category: LOGIC, outcome: 'covered' });
  const unknownOutcome: BranchWithoutOutcome = { ...known, outcome: undefined };
  const lines = sourceLines([
    { ...source({ path: 'C.cs', startLine: 1, text: 'if (x) A();' }), branches: [unknownOutcome] },
  ]);
  assert.equal(lines[0].title, "Logic → Can't tell");
});

test('old-format counters render no NaN, Infinity or undefined text', () => {
  const old: OldFormatCounts = { inventory: 4, decisionMeasurable: 3, complete: 1, notReached: 2, exercised: 1 };
  assert.equal(coverageSegments(old).length, 0);
  assert.doesNotMatch(
    coverageLabels(old)
      .map((label) => label.text)
      .join(' '),
    /NaN|Infinity|undefined/,
  );
  const categories = [{ category: LOGIC, counts: old }];
  const view = singleTypeView(categories, []);
  assert.doesNotMatch(visibleText(descendantsOf(view)), /NaN|Infinity|undefined/);
  const header = reportScript.buildRunHeader(
    runWith({ passed: 1, failed: 0, skipped: 0, totalMs: 1 }, GENERATED_AT, {
      ...coverage({ categories: [] }),
      categories,
    }),
  );
  assert.doesNotMatch(visibleText(descendantsOf(header)), /NaN|Infinity|undefined/);
});

// ---- the coverage tree ----

test('coverage opens on the whole run as a tree with assemblies in name order', () => {
  const view = treeView();
  const rows = treeRows(view);
  assert.deepEqual(rows.map(rowName), ['Whole run', 'Alpha', 'Zeta']);
  assert.equal(rows[0].attributes['aria-level'], '1');
  assert.equal(rows[0].attributes['aria-expanded'], 'true');
  assert.equal(rows[1].attributes['aria-level'], '2');
  assert.equal(rows[1].attributes['aria-expanded'], 'false');
  assert.equal(rows[0].attributes['aria-selected'], 'true');
  assert.equal(rows[0].attributes.tabindex, '0');
  assert.equal(rows[1].attributes.tabindex, '-1');
  assert.ok(descendantsOf(view).some((node) => node.attributes.role === 'treegrid'));
  const retiredNavigation = (node: FakeElement): boolean =>
    node.className === 'coverage-child' || node.className === 'coverage-breadcrumbs';
  assert.equal(descendantsOf(view).some(retiredNavigation), false);
  assert.equal(detailName(view), 'Whole run');
});

test('tree rows show covered of measurable logic branches, not covered and partly covered counts', () => {
  const view = treeView();
  const zeta = descendantsOf(rowNamed(view, 'Zeta'));
  const cell = (key: string): string =>
    firstWithClass(zeta, `coverage-cell coverage-cell-number coverage-cell-${key}`).textContent;
  assert.ok(zeta.some((node) => node.className === 'coverage-row-score' && node.textContent === '0/6'));
  assert.equal(cell('missed'), '5');
  assert.equal(cell('partial'), '1');
  const bar = firstWithClass(zeta, 'coverage-bar');
  assert.equal(bar.attributes.role, 'img');
  assert.equal(bar.attributes['aria-label'], '1 partly covered · 5 not covered');
  const zetaTitle = rowNamed(view, 'Zeta').title;
  assert.match(zetaTitle, /Argument checks: 1 of 3 covered; 2 not covered/);
  assert.match(zetaTitle, /Logic: 0 of 6 covered; 1 partly covered; 5 not covered; 1 can't tell/);
  assert.ok(descendantsOf(rowNamed(view, 'Alpha')).some((node) => node.textContent === '2/2'));
  const headers = descendantsOf(view)
    .filter((node) => node.attributes.role === 'columnheader')
    .map(
      (header) =>
        required(
          descendantsOf(header).find((child) => child.tag === 'button'),
          'a button',
        ).textContent,
    );
  assert.deepEqual(headers, ['Scope', 'Logic covered', 'Not covered', 'Partly covered']);
});

test('a row whose logic branches are all unknown shows no score', () => {
  const view = singleTypeView(logic({ inventory: 3, unknown: 3 }), []);
  const row = descendantsOf(rowNamed(view, 'Api'));
  assert.equal(firstWithClass(row, 'coverage-row-score').textContent, '—');
  assert.equal(
    row.some((node) => node.className === 'coverage-bar'),
    false,
  );
  const overview = firstWithClass(descendantsOf(view), 'coverage-scope-overview');
  assert.deepEqual(
    overview.children.map((n) => n.className),
    ['coverage-preview-name', 'coverage-flow'],
  );
});

test('expanding rows reveals the hierarchy and collapsing hides it again', () => {
  const view = treeView();
  const fullyExpanded = ['Whole run', 'Alpha', 'Zeta', 'Z', 'Billing', 'Charge()', 'Refund()'];
  toggleRows(view, 'Zeta', 'Z', 'Billing');
  assert.deepEqual(visibleRowNames(view), fullyExpanded);
  assert.deepEqual(
    treeRows(view).map((row) => row.attributes['aria-level']),
    ['1', '2', '2', '3', '4', '5', '5'],
  );
  assert.equal(rowNamed(view, 'Charge()').attributes['aria-expanded'], undefined);
  assert.equal(rowNamed(view, 'Charge()').title.split('\n')[0], 'Z.Billing.Charge()');
  toggleRows(view, 'Zeta');
  assert.deepEqual(visibleRowNames(view), ['Whole run', 'Alpha', 'Zeta']);
  // Expanding again restores the rows below as they were.
  toggleRows(view, 'Zeta');
  assert.deepEqual(visibleRowNames(view), fullyExpanded);
  assert.equal(selectedName(view), 'Whole run');
});

test('a selected scope shows its per-kind summary and a selected method shows its source', () => {
  const view = treeView();
  const nodes = (): FakeElement[] => descendantsOf(view);
  assert.ok(firstWithClass(nodes(), 'coverage-review-file').open);
  select(view, 'Zeta');
  assert.equal(detailName(view), 'Zeta');
  assert.ok(nodes().some((node) => node.textContent === 'No source snippets in this scope.'));
  assert.equal(
    nodes().some((node) => node.className === 'coverage-source'),
    false,
  );

  toggleRows(view, 'Alpha', 'A', 'Worker');
  select(view, 'Run(…)');
  assert.equal(detailName(view), 'A.Worker.Run(…)');
  assert.ok(nodes().some((node) => node.className === 'coverage-source'));
  assert.ok(nodes().some((node) => node.className === 'coverage-syntax-plain' && node.textContent.includes('Run();')));
  assert.equal(
    nodes().some((node) => node.className === 'coverage-kind-name'),
    false,
  );
  assert.equal(rowNamed(view, 'Run(…)').attributes['aria-selected'], 'true');
});

test('arrow keys move the selection and expand or collapse rows', () => {
  const view = treeView();
  const isExpanded = (name: string): string | undefined => rowNamed(view, name).attributes['aria-expanded'];
  press(treeRows(view)[0], 'ArrowDown');
  assert.equal(selectedName(view), 'Alpha');
  press(rowNamed(view, 'Alpha'), 'ArrowRight');
  assert.equal(isExpanded('Alpha'), 'true');
  assert.equal(selectedName(view), 'Alpha');
  press(rowNamed(view, 'Alpha'), 'ArrowRight');
  assert.equal(selectedName(view), 'A');
  assert.equal(detailName(view), 'A');
  press(rowNamed(view, 'A'), 'ArrowLeft');
  assert.equal(selectedName(view), 'Alpha');
  press(rowNamed(view, 'Alpha'), 'ArrowLeft');
  assert.equal(isExpanded('Alpha'), 'false');
  press(rowNamed(view, 'Alpha'), 'End');
  assert.equal(selectedName(view), 'Zeta');
  press(rowNamed(view, 'Zeta'), 'Enter');
  assert.equal(isExpanded('Zeta'), 'true');
  press(rowNamed(view, 'Zeta'), 'Home');
  assert.equal(selectedName(view), 'Whole run');
  // Exactly one row is in the tab order (roving tabindex).
  assert.equal(treeRows(view).filter((row) => row.attributes.tabindex === '0').length, 1);
});

/** The column header whose sort button reads `label`. */
function columnHeader(view: FakeElement, label: string): FakeElement {
  const hasButton = (header: FakeElement): boolean =>
    descendantsOf(header).some((child) => child.tag === 'button' && child.textContent === label);
  return required(
    descendantsOf(view).find((node) => node.attributes.role === 'columnheader' && hasButton(node)),
    `a column header "${label}"`,
  );
}

function clickSortButton(view: FakeElement, label: string): void {
  required(
    descendantsOf(columnHeader(view, label)).find((node) => node.tag === 'button'),
    `the sort button of "${label}"`,
  ).dispatch('click');
}

test('column headers sort each level and a second click reverses the order', () => {
  const view = treeView();
  const sortOrder = (label: string): string | undefined => columnHeader(view, label).attributes['aria-sort'];
  assert.equal(sortOrder('Scope'), 'ascending');
  toggleRows(view, 'Zeta', 'Z', 'Billing');

  clickSortButton(view, 'Not covered');
  assert.deepEqual(visibleRowNames(view), ['Whole run', 'Zeta', 'Z', 'Billing', 'Charge()', 'Refund()', 'Alpha']);
  assert.equal(sortOrder('Not covered'), 'descending');
  assert.equal(sortOrder('Scope'), 'none');

  clickSortButton(view, 'Not covered');
  assert.deepEqual(visibleRowNames(view), ['Whole run', 'Alpha', 'Zeta', 'Z', 'Billing', 'Refund()', 'Charge()']);
  assert.equal(sortOrder('Not covered'), 'ascending');

  clickSortButton(view, 'Partly covered');
  assert.deepEqual(visibleRowNames(view).slice(1, 6), ['Zeta', 'Z', 'Billing', 'Refund()', 'Charge()']);
  clickSortButton(view, 'Logic covered');
  assert.deepEqual(visibleRowNames(view).slice(1, 3), ['Zeta', 'Z']);
  clickSortButton(view, 'Scope');
  assert.deepEqual(visibleRowNames(view).slice(0, 3), ['Whole run', 'Alpha', 'Zeta']);
});

test('the tree width splitter writes the grid property and survives tree changes', () => {
  const view = treeView();
  const nodes = (): FakeElement[] => descendantsOf(view);
  const findSplitter = (): FakeElement | undefined =>
    nodes().find((node) => node.attributes['aria-label'] === 'Tree width');
  assert.equal(nodes().filter((node) => node.attributes.role === 'separator').length, 1);
  const splitter = required(findSplitter(), 'the tree width splitter');
  const start = Number(splitter.attributes['aria-valuenow']);

  splitter.dispatch('keydown', { key: 'ArrowRight' });
  assert.equal(splitter.attributes['aria-valuenow'], String(start + 2));
  const findings = firstWithClass(nodes(), 'coverage-findings');
  assert.equal(findings.style.getPropertyValue('--coverage-list-size'), `${start + 2}%`);

  toggleRows(view, 'Zeta');
  select(view, 'Zeta');
  assert.equal(findSplitter(), splitter);
  assert.equal(splitter.attributes['aria-valuenow'], String(start + 2));
});

// ---- the branch flow and filtering by band ----

test('a selected scope shows its branch flow and a selected method does not', () => {
  const view = treeView();
  const charts = (): FakeElement[] => descendantsOf(view).filter((node) => node.tag === 'svg');
  assert.equal(charts().length, 1);
  assert.match(charts()[0].attributes['aria-label'] ?? '', /Logic: 9/);
  select(view, 'Zeta');
  assert.equal(charts().length, 1);
  assert.match(charts()[0].attributes['aria-label'] ?? '', /Argument checks: 3\. Logic: 7/);
  toggleRows(view, 'Alpha', 'A', 'Worker');
  select(view, 'Run(…)');
  assert.equal(charts().length, 0);
});

/** Is the "filtered by" notice above the tree showing `label`? */
function treeFilterShows(view: FakeElement, label: string): boolean {
  return descendantsOf(view).some(
    (node) =>
      node.className === 'coverage-tree-filter' && descendantsOf(node).some((child) => child.textContent === label),
  );
}

test('a band filters the tree to scopes with branches in it until it is cleared', () => {
  const view = treeView();
  const notCovered = 'Logic → Not covered';
  band(view, notCovered).dispatch('click');
  assert.deepEqual(visibleRowNames(view), ['Whole run', 'Zeta']);
  assert.equal(band(view, notCovered).attributes['aria-pressed'], 'true');
  assert.ok(treeFilterShows(view, notCovered));
  toggleRows(view, 'Zeta', 'Z', 'Billing');
  assert.deepEqual(visibleRowNames(view), ['Whole run', 'Zeta', 'Z', 'Billing', 'Charge()', 'Refund()']);
  select(view, 'Zeta');
  assert.equal(band(view, notCovered).attributes['aria-pressed'], 'true');

  // Clicking the selected band again clears the filter.
  band(view, notCovered).dispatch('click');
  assert.deepEqual(visibleRowNames(view), ['Whole run', 'Alpha', 'Zeta', 'Z', 'Billing', 'Charge()', 'Refund()']);
  assert.equal(
    descendantsOf(view).some((node) => node.className === 'coverage-tree-filter'),
    false,
  );

  select(view, 'Zeta');
  band(view, 'Logic → Partly covered').dispatch('click');
  assert.deepEqual(visibleRowNames(view), ['Whole run', 'Zeta', 'Z', 'Billing', 'Refund()']);
  clearFilter(view);
  select(view, 'Whole run');
  band(view, 'Logic → Covered').dispatch('click');
  assert.deepEqual(visibleRowNames(view), ['Whole run', 'Alpha']);
  clearFilter(view);
  assert.deepEqual(visibleRowNames(view).slice(0, 3), ['Whole run', 'Alpha', 'Zeta']);
});

interface SnippetExtras {
  branch?: Partial<ReportCoverageBranch>;
  source?: Partial<ReportCoverageSource>;
}

/** A one-line logic source snippet in C.cs whose whole text is one branch with `outcome`. */
function snippet(text: string, startLine: number, outcome: string, extra: SnippetExtras = {}): ReportCoverageSource {
  const only = branch({ start: 0, length: text.length, category: LOGIC, outcome, ...extra.branch });
  return source({ path: 'C.cs', startLine, text, branches: [only], ...extra.source });
}

test('under a band a method shows only the snippets with branches in that band', () => {
  const categories = logic({ inventory: 2, uncovered: 2 });
  const sources = [snippet('if (other) Skip();', 10, 'covered'), snippet('if (large) Skip();', 20, 'uncovered')];
  const view = singleTypeView(categories, [method('N.C.Large()', categories, sources)]);
  band(view, 'Logic → Not covered').dispatch('click');
  const lines = descendantsOf(view).filter((n) => n.getAttribute('data-source-line'));
  assert.deepEqual(
    lines.map((n) => n.getAttribute('data-source-line')),
    ['20'],
  );
  toggleRows(view, 'Api', 'N', 'C');
  select(view, 'Large()');
  assert.deepEqual(snippetChoices(view), ['C.cs:20']);
  assert.ok(descendantsOf(view).some((node) => node.className === 'coverage-branch-match'));
});

test('a partly covered band filters methods and snippets by the branch outcome', () => {
  const categories = logic({ inventory: 3, partial: 1, uncovered: 1, unknown: 1 });
  const withExecution = (text: string, line: number, outcome: string, reason: string | null = null) =>
    snippet(text, line, outcome, { branch: { reason }, source: { execution: [] } });
  const sources = [
    withExecution('if (a) A();', 10, 'uncovered'),
    withExecution('if (b) B();', 20, 'partial'),
    withExecution('x ?? y', 30, 'unknown', 'expression'),
  ];
  const view = singleTypeView(categories, [method('N.C.Mixed()', categories, sources)]);
  band(view, 'Logic → Partly covered').dispatch('click');
  toggleRows(view, 'Api', 'N', 'C');
  select(view, 'Mixed()');
  assert.deepEqual(snippetChoices(view), ['C.cs:20']);

  // In the source pane, only the line with a partly covered branch matches the band.
  const twoLines = source({
    path: 'C.cs',
    startLine: 1,
    text: 'A();\nB();',
    branches: [
      branch({ start: 0, length: 4, category: LOGIC, outcome: 'uncovered' }),
      branch({ start: 5, length: 4, category: LOGIC, outcome: 'partial' }),
    ],
  });
  const panel = descendantsOf(reportScript.buildCoverageSource([twoLines], { from: 'kind:4', key: 'partial' }));
  const matching = panel.filter((node) => node.className.split(' ').includes('coverage-source-match'));
  assert.deepEqual(
    matching.map((node) => node.attributes['data-source-line']),
    ['2'],
  );
});

test('a source line names each branch outcome and explains why an unknown one cannot be told', () => {
  const lines = sourceLines([
    source({
      path: 'C.cs',
      startLine: 1,
      text: 'catch (E e) when (Check(e)) { }\nif (x) A();',
      branches: [
        branch({ start: 0, length: 31, category: ERROR_HANDLING, outcome: 'unknown', reason: 'filter' }),
        branch({ start: 32, length: 11, category: LOGIC, outcome: 'covered', reason: null }),
      ],
    }),
  ]);
  assert.equal(lines[0].title, `Error handling → Can't tell: ${COVERAGE_REASONS.filter}`);
  assert.equal(lines[1].title, 'Logic → Covered');
});

/** Sum of `count` over the links that satisfy `predicate`. */
const linkTotal = (flow: { links: FlowLink[] }, predicate: (link: FlowLink) => boolean): number =>
  flow.links.filter(predicate).reduce((sum, link) => sum + link.count, 0);

test('branch flow conserves counts from each kind to at most the four outcomes, in order', () => {
  const flow = reportScript.coverageFlow([
    { category: LOGIC, counts: counts({ inventory: 10, covered: 2, partial: 3, uncovered: 2, unknown: 3 }) },
    { category: ARGUMENT_CHECKS, counts: counts({ inventory: 3, covered: 1, unknown: 2 }) },
    { category: ERROR_HANDLING, counts: counts({ inventory: 2, unknown: 2 }) },
    { category: null, counts: counts({ inventory: 2, uncovered: 2 }) },
  ]);
  const kinds = flow.nodes.filter((node) => node.column === 0);
  const outcomes = flow.nodes.filter((node) => node.column === 1);
  assert.equal(
    flow.nodes.some((node) => node.id === 'all'),
    false,
  );
  assert.equal(
    kinds.reduce((sum, node) => sum + node.count, 0),
    17,
  );
  assert.deepEqual(local(outcomes.map((node) => node.key)), OUTCOME_KEYS);
  assert.deepEqual(local(outcomes.map((node) => node.label)), local(COVERAGE_OUTCOMES.map((outcome) => outcome.label)));
  // Every outcome node receives exactly its count; every kind node sends exactly its count.
  for (const node of flow.nodes) {
    if (node.column > 0)
      assert.equal(
        linkTotal(flow, (link) => link.to === node.id),
        node.count,
      );
    if (node.column < 1)
      assert.equal(
        linkTotal(flow, (link) => link.from === node.id),
        node.count,
      );
  }
  assert.equal(
    required(
      flow.nodes.find((node) => node.id === 'outcome:unknown'),
      'the unknown node',
    ).count,
    7,
  );
  assert.equal(
    required(
      flow.nodes.find((node) => node.id === 'kind:null'),
      'the uncategorised node',
    ).count,
    2,
  );
});

test('branch flow omits outcomes nothing reached', () => {
  const flow = reportScript.coverageFlow([
    { category: BranchCategory.NullPropagation, counts: counts({ inventory: 4, partial: 1, unknown: 3 }) },
  ]);
  const outcomes = flow.nodes.filter((node) => node.column === 1);
  assert.deepEqual(local(outcomes.map((node) => node.key)), ['partial', 'unknown']);
});

test('an empty branch inventory produces no flow bands', () => {
  assert.equal(reportScript.coverageFlow([]).links.length, 0);
});

test('band focus suppresses rectangular outline and follows SVG path', () => {
  assert.match(template, /\.coverage-flow-link:focus\s*\{outline:none/);
  assert.match(template, /\.coverage-flow-link\[aria-pressed="true"\]\s*\{[^}]*stroke:var\(--ink\)/);
  assert.match(template, /\.coverage-flow-link:focus-visible\s*\{[^}]*stroke:var\(--ink\)/);
});

// ---- the source pane ----

test('method source is rendered as safe text with line numbers and branch marks', () => {
  const categories = logic({ inventory: 1, uncovered: 1 });
  const finance = source({
    path: 'Finance.cs',
    startLine: 12,
    notExecutedLines: [12],
    text: 'if (flag) return "<script>";',
    tokens: [
      { start: 0, length: 2, kind: 'keyword' },
      { start: 17, length: 8, kind: 'string' },
    ],
    branches: [branch({ start: 0, length: 25, category: LOGIC, outcome: 'uncovered' })],
  });
  const calculate = method('N.Finance.Calculate()', categories, [finance]);
  const view = reportScript.buildCoverageReport(
    coverage({
      categories,
      types: [{ assembly: 'Api', namespace: 'N', name: 'N.Finance', categories, methods: [calculate] }],
    }),
  );
  toggleRows(view, 'Api', 'N', 'Finance');
  select(view, 'Calculate()');
  const nodes = descendantsOf(view);
  assert.ok(nodes.some((node) => node.className === 'coverage-source'));
  assert.ok(nodes.some((node) => node.className.includes('coverage-source-missed')));
  assert.ok(nodes.some((node) => node.textContent === '12'));
  assert.ok(nodes.some((node) => node.className === 'coverage-syntax-keyword' && node.textContent === 'if'));
  assert.ok(nodes.some((node) => node.className.includes('coverage-source-match')));
  assert.equal(
    nodes.some((node) => node.tag === 'script'),
    false,
  );
});

test('snippet choices switch one source pane and the choice survives reselecting the method', () => {
  const categories = (count: number): ReportCoverageCategory[] => logic({ inventory: count, uncovered: count });
  const view = singleTypeView(categories(3), [
    method('N.C.Small()', categories(1), [snippet('if (small) Skip();', 10, 'uncovered')]),
    method('N.C.Large()', categories(2), [
      snippet('if (large) Skip();', 20, 'uncovered'),
      snippet('if (other) Skip();', 30, 'uncovered'),
    ]),
  ]);
  const nodes = (): FakeElement[] => descendantsOf(view);
  const shownCode = (): string => codeText(view);
  const sourcePaneCount = (): number => withClass(nodes(), 'coverage-source-code').length;

  toggleRows(view, 'Api', 'N', 'C');
  select(view, 'Large()');
  assert.equal(sourcePaneCount(), 1);
  assert.match(shownCode(), /large/);
  assert.doesNotMatch(shownCode(), /other|small/);

  required(
    nodes().find((node) => node.className === 'coverage-snippet-choice' && node.textContent.includes(':30')),
    'the snippet choice for line 30',
  ).dispatch('click');
  assert.match(shownCode(), /other/);
  assert.doesNotMatch(shownCode(), /large/);

  select(view, 'Small()');
  assert.match(shownCode(), /small/);
  assert.doesNotMatch(shownCode(), /large|other/);
  assert.equal(sourcePaneCount(), 1);
});

// ---- the coverage hierarchy ----

test('drill-down groups semantic namespaces and preserves nested type identity', () => {
  const halfCovered = logic({ inventory: 2, covered: 1, uncovered: 1 });
  const tree = reportScript.coverageHierarchy([
    {
      assembly: 'Api',
      namespace: 'Business',
      name: 'Business.Outer.Inner',
      categories: halfCovered,
      methods: [method('Business.Outer.Inner.Calculate()', halfCovered)],
    },
    {
      assembly: 'Api',
      namespace: 'Business',
      name: 'Business.Finance',
      categories: logic({ inventory: 8, uncovered: 8 }),
      methods: [],
    },
    {
      assembly: 'Other',
      namespace: '',
      name: 'Program',
      categories: [{ category: ARGUMENT_CHECKS, counts: counts({ inventory: 1, unknown: 1 }) }],
      methods: [],
    },
  ]);
  assert.equal(tree.children.length, 2);
  const assembly = required(
    tree.children.find((node) => node.name === 'Api'),
    'the Api assembly',
  );
  assert.equal(assembly.children.length, 1);
  assert.equal(assembly.children[0].name, 'Business');
  assert.equal(assembly.children[0].children[0].name, 'Outer.Inner');
  assert.equal(coverageRank(assembly, LOGIC).fraction, 0.1);
  assert.equal(assembly.categories[0].counts.inventory, 10);
  const calculate = assembly.children[0].children[0].children[0];
  assert.equal(calculate.level, 'method');
  assert.equal(calculate.categories[0].counts.covered, 1);
  assert.equal(tree.children[1].children[0].name, '(global namespace)');
});

test('missing namespace metadata is explicit and never inferred from nested type names', () => {
  const tree = reportScript.coverageHierarchy([
    { assembly: 'Api', namespace: null, name: 'Business.Outer.Inner', categories: [], methods: [] },
  ]);
  assert.equal(tree.children[0].children[0].name, '(namespace unavailable)');
});

// ---- execution marks ----

test('execution ranges distinguish statements on one line and preserve uncovered context', () => {
  const marked = source({
    path: 'C.cs',
    startLine: 1,
    text: 'A(); B(); // note',
    tokens: [{ start: 10, length: 7, kind: 'comment' }],
    execution: [
      { start: 0, length: 4, state: 'executed' },
      { start: 5, length: 4, state: 'missed' },
    ],
  });
  const nodes = descendantsOf(reportScript.buildCoverageSource([marked], null));
  assert.ok(nodes.some((node) => node.className === 'coverage-execution-executed' && node.title === 'Executed'));
  assert.ok(nodes.some((node) => node.className === 'coverage-execution-missed' && node.title === 'Not executed'));
  assert.ok(nodes.some((node) => node.className === 'coverage-syntax-comment' && node.textContent === '// note'));
});

test('path counts show frequencies without guessing semantic arm labels', () => {
  const twoPaths = branch({ start: 0, length: 14, category: LOGIC, outcome: 'partial', pathHits: [2, 3917] });
  const flag = source({ path: 'C.cs', startLine: 1, text: 'if (flag) A();', branches: [twoPaths] });
  const view = reportScript.buildCoverageSource([flag], null);
  const labels = withClass(descendantsOf(view), 'coverage-path-hits')
    .map((node) => node.textContent)
    .join('');
  assert.match(labels, /2\/3,919/);
  assert.match(labels, /0\.05%/);
  assert.match(labels, /3,917\/3,919/);
  assert.doesNotMatch(labels, /true|false|then|else/);
});

test('specific arm execution overrides enclosing mixed expression evidence', () => {
  const ternary = source({
    path: 'C.cs',
    startLine: 1,
    text: 'b ? Yes() : No()',
    execution: [
      { start: 0, length: 16, state: 'partial' },
      { start: 0, length: 1, state: 'executed' },
      { start: 4, length: 5, state: 'missed' },
      { start: 12, length: 4, state: 'executed' },
    ],
  });
  const marks = descendantsOf(reportScript.buildCoverageSource([ternary], null)).filter((node) =>
    node.className.startsWith('coverage-execution-'),
  );
  const marked = (state: string, text: string): boolean =>
    marks.some((node) => node.className === `coverage-execution-${state}` && node.children[0].textContent === text);
  assert.ok(marked('executed', 'b'));
  assert.ok(marked('missed', 'Yes()'));
  assert.ok(marked('executed', 'No()'));
  assert.ok(!marks.some((node) => node.className === 'coverage-execution-partial'));
  assert.match(
    firstWithClass(sourceLines([ternary])[0].children, 'coverage-source-number').title,
    /Partly covered range/,
  );
});

// ---- the run header ----

test('compact run header keeps summary and measured logic score inline', () => {
  const view = reportScript.buildRunHeader(
    runWith(
      { passed: 4, failed: 1, skipped: 2, totalMs: 3210 },
      GENERATED_AT,
      coverage({
        categories: [
          { category: ARGUMENT_CHECKS, counts: counts({ inventory: 99, covered: 99 }) },
          { category: LOGIC, counts: counts({ inventory: 5, covered: 1, partial: 1, uncovered: 1, unknown: 2 }) },
        ],
      }),
    ),
  );
  const nodes = descendantsOf(view);
  assert.match(
    nodeTexts(nodes),
    /Passed.*4.*Failed.*1.*Skipped.*2.*Logical.*33%.*Wall clock.*3.21 s.*2026-10-11 11:36:52/,
  );
  assert.equal(withClass(nodes, 'summary-score').length, 1);
  const title = firstWithClass(nodes, 'summary-score').title;
  assert.ok(title.includes('1 of 3 logic branches covered'), title);
  assert.ok(title.includes("2 can't tell"), title);
  assert.doesNotMatch(title, /excluded/);
});

/**
 * Coverage that is reported but has nothing the header can turn into a percentage: pending, all
 * unknown, old format. The header still shows the coverage section with its score box.
 */
const COVERAGE_WITHOUT_SCORE: AnyCoverage[] = [
  coverage({
    status: 'pending',
    branchPaths: { covered: 5, total: 5 },
    categories: logic({ inventory: 5, covered: 5 }),
  }),
  coverage({ categories: logic({ inventory: 5, unknown: 5 }) }),
  {
    ...coverage({ categories: [] }),
    categories: [{ category: LOGIC, counts: { decisionMeasurable: 3, complete: 1 } }],
  },
];

/** The nodes of a run header for an empty run with this coverage. */
function emptyRunHeaderNodes(runCoverage: AnyCoverage | undefined): FakeElement[] {
  const summary = { passed: 0, failed: 0, skipped: 0, totalMs: 0 };
  return descendantsOf(reportScript.buildRunHeader(runWith(summary, GENERATED_AT, runCoverage)));
}

/** No header text shows a broken or invented number. */
function assertNoInventedNumbers(nodes: FakeElement[]): void {
  assert.equal(
    nodes.some((node) => /NaN|Infinity|undefined|100%|0%/.test(node.textContent)),
    false,
  );
}

test('header without coverage has no logic score box', () => {
  const nodes = emptyRunHeaderNodes(undefined);
  assertNoInventedNumbers(nodes);
  assert.equal(withClass(nodes, 'summary-score').length, 0);
});

test('header does not invent a logic score without measurable branches', () => {
  for (const runCoverage of COVERAGE_WITHOUT_SCORE) {
    const nodes = emptyRunHeaderNodes(runCoverage);
    assertNoInventedNumbers(nodes);
    // The score box is there and shows a dash.
    const score = nodes.find((node) => node.className === 'summary-score');
    assert.ok(score, JSON.stringify(runCoverage));
    assert.equal(firstWithClass(descendantsOf(score), 'summary-number').textContent, '—');
    assert.doesNotMatch(score.title, /NaN|Infinity|undefined|excluded/);
  }
});

test('run header exposes pass or fail state for the logo', () => {
  for (const failed of [0, 1]) {
    const summary = { passed: 4, failed, skipped: 0, totalMs: 10 };
    const view = reportScript.buildRunHeader(runWith(summary, GENERATED_AT));
    assert.equal(view.attributes['data-run-status'], failed ? 'fail' : 'pass');
  }
});

// ---- collection notes ----

/** The text of a <summary> element: its non-empty text nodes joined by spaces. */
const summaryText = (summary: FakeElement): string =>
  descendantsOf(summary)
    .map((node) => node.textContent)
    .filter(Boolean)
    .join(' ');

test('coverage notes fold into the reported source caption and count warnings', () => {
  const categories = logic({ inventory: 1, covered: 1 });
  const types = [{ assembly: 'Api', namespace: 'N', name: 'N.C', categories, methods: [] }];
  const coverageWith = (diagnostics: string[]): FakeElement[] =>
    emptyRunHeaderNodes(coverage({ categories, types, diagnostics }));
  const nodes = coverageWith([
    'Source scope: runtime dependencies of Tests',
    'Lib(net10.0): excluded by coverage settings',
    'Api: compilation has errors; all outcomes remain unverified',
  ]);
  const retiredLayout = (node: FakeElement): boolean =>
    node.className === 'coverage-counts' || node.className === 'coverage-diagnostics' || node.tag === 'table';
  assert.equal(nodes.some(retiredLayout), false);
  assert.equal(
    nodes.some((node) => node.textContent === 'Collection details'),
    false,
  );
  const details = firstWithClass(nodes, 'coverage-collection');
  assert.equal(details.children[1].getAttribute('popover'), 'auto');
  assert.equal(details.children[0].tag, 'button');
  assert.equal(summaryText(details.children[0]), 'Assemblies covered 1');
  const groups = descendantsOf(details).filter((n) => n.tag === 'section');
  assert.deepEqual(groups.map(summaryText), [
    'Roots Tests',
    'Included Api',
    'Excluded Lib net10.0',
    'Warnings Api: compilation has errors; all outcomes remain unverified',
  ]);
  const times = firstWithClass(nodes, 'summary-times');
  assert.equal(times.children[0], details);
  assert.match(summaryText(times.children[1]), /Wall clock/);
  for (const diagnostics of [[], ['Source scope: runtime dependencies of Tests']]) {
    assert.equal(
      summaryText(firstWithClass(coverageWith(diagnostics), 'coverage-collection').children[0]),
      'Assemblies covered 1',
    );
  }
});

// ---- view tabs and the tests list ----

const buttonsIn = (node: FakeElement): FakeElement[] => descendantsOf(node).filter((child) => child.tag === 'button');

test('report tabs build each view once and preserve its existing DOM when switching', () => {
  const tabs = el('nav');
  const changes: string[] = [];
  const builds = { tests: 0, coverage: 0 };
  const tests = el('div');
  const coverageView = el('div');
  tests.scrollTop = 123;
  const views = [
    {
      key: 'tests',
      label: 'Tests',
      build: () => {
        builds.tests++;
        return tests;
      },
    },
    {
      key: 'coverage',
      label: 'Coverage',
      build: () => {
        builds.coverage++;
        return coverageView;
      },
    },
  ];
  const app = reportScript.buildReportViews(views, tabs, (key) => changes.push(key), 'coverage');
  const [testsTab, coverageTab] = buttonsIn(tabs);
  assert.equal(builds.tests, 0);
  assert.equal(builds.coverage, 1);
  testsTab.dispatch('click');
  coverageTab.dispatch('click');
  testsTab.dispatch('click');
  assert.deepEqual(builds, { tests: 1, coverage: 1 });
  assert.equal(tests.scrollTop, 123);
  const view = (id: string): FakeElement =>
    required(
      descendantsOf(app).find((node) => node.id === id),
      id,
    );
  assert.equal(view('report-view-tests').hidden, false);
  assert.equal(view('report-view-coverage').hidden, true);
  assert.equal(testsTab.attributes['aria-selected'], 'true');
  assert.equal(changes.at(-1), 'tests');
});

/** A scenario of class `methodName`'s type, for the tests list. */
const listedScenario = (
  scenarioId: string,
  methodName: string,
  displayName: string,
  status = 'passed',
): ReportScenario => ({
  scenarioId,
  methodName,
  displayName,
  classDisplayName: null,
  startedAtUtc: GENERATED_AT,
  status,
  durationMs: 1,
  steps: [],
  resources: [],
  links: [],
  uses: [],
  waitedMs: 0,
  waitedFor: null,
});

/** Builds the tests list and returns it with the ids of the scenarios it rendered, in order. */
function renderTestsList(scenarios: ReportScenario[]): { app: FakeElement; rendered: string[] } {
  const rendered: string[] = [];
  const app = reportScript.buildTestsReport({ scenarios }, (scenario) => {
    rendered.push(scenario.scenarioId);
    return el('section', 'card');
  });
  return { app, rendered };
}

test('tests render scenarios as a narrative in registration order without a sidebar', () => {
  const { app, rendered } = renderTestsList([
    listedScenario('pass', 'N.C.Pass', 'books'),
    listedScenario('fail', 'N.C.Fail', 'rejects', 'failed'),
  ]);
  assert.deepEqual(rendered, ['pass', 'fail']);
  assert.equal(
    descendantsOf(app).some((node) => node.className.includes('tests-sidebar')),
    false,
  );
});

test('tests-only reports have an operable Tests tab and empty-run state', () => {
  const tabs = el('nav');
  const emptyRun = (): FakeElement =>
    reportScript.buildTestsReport({ scenarios: [] }, () => {
      throw new Error('empty run');
    });
  const app = reportScript.buildReportViews(
    [{ key: 'tests', label: 'Tests', build: emptyRun }],
    tabs,
    () => {
      // The test does not follow view changes.
    },
    'tests',
  );
  assert.equal(buttonsIn(tabs).length, 1);
  assert.ok(descendantsOf(app).some((node) => node.textContent === 'No scenarios in this run.'));
});

test('outcome chart exposes counts and filters by clicking a status', () => {
  const selected: string[] = [];
  const statuses = [{ status: 'passed' }, { status: 'passed' }, { status: 'failed' }, { status: 'skipped' }];
  const chart = reportScript.buildScenarioOutcomes(statuses, 'all', (key) => selected.push(key));
  const nodes = descendantsOf(chart);
  const button = (label: string): FakeElement =>
    required(
      nodes.find((node) => node.tag === 'button' && node.attributes['aria-label'] === label),
      `a button "${label}"`,
    );
  assert.ok(nodes.some((node) => node.tag === 'svg'));
  button('Failed: 1 scenario').dispatch('click');
  assert.deepEqual(selected, ['failed']);
  assert.ok(nodes.some((node) => node.attributes['aria-label'] === 'Passed: 2 scenarios'));
  button('All: 4 scenarios').dispatch('click');
  assert.deepEqual(selected, ['failed', 'all']);
});

test('header summary buttons contain separate logic and collector totals and control the views', () => {
  const header = reportScript.buildRunHeader(
    runWith(
      { passed: 4, failed: 1, skipped: 2, totalMs: 3000 },
      GENERATED_AT,
      coverage({
        branchPaths: { covered: 9, total: 16 },
        categories: logic({ inventory: 3, covered: 1, uncovered: 2 }),
      }),
    ),
  );
  const nodes = descendantsOf(header);
  const sectionButton = (view: string): FakeElement | undefined =>
    nodes.find((node) => node.tag === 'button' && node.dataset.view === view);
  const tests = sectionButton('tests');
  const coverageButton = sectionButton('coverage');
  assert.ok(tests);
  assert.ok(coverageButton);
  assert.match(nodeTexts(descendantsOf(tests)), /Scenarios.*Passed.*4.*Failed.*1.*Skipped.*2/);
  assert.match(nodeTexts(descendantsOf(coverageButton)), /Coverage.*Logical.*33%.*Total.*56%/);

  // The header's section buttons become the view tabs.
  const changes: string[] = [];
  const tabHost = required(
    nodes.find((node) => node.id === 'report-tabs'),
    'the report tabs',
  );
  const views = [
    { key: 'tests', label: 'Tests', build: () => el('div') },
    { key: 'coverage', label: 'Coverage', build: () => el('div') },
  ];
  reportScript.buildReportViews(views, tabHost, (key) => changes.push(key), 'tests');
  coverageButton.dispatch('click');
  assert.equal(changes.at(-1), 'coverage');
  tests.dispatch('click');
  assert.equal(changes.at(-1), 'tests');
  assert.equal(buttonsIn(tabHost).length, 2);
  assert.equal(descendantsOf(header).filter((node) => node.attributes['data-generated'] === 'true').length, 1);
});

test('step notes are visible text independent of collapsed details, with markup escaped', () => {
  assert.equal(reportScript.stepNotesHtml(undefined), '');
  assert.equal(reportScript.stepNotesHtml([]), '');
  const html = reportScript.stepNotesHtml(['Why <script>alert("x")</script>', 'Seed 042\nUse a known value']);
  assert.ok(html.includes('Why &lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt;'));
  assert.ok(html.includes('Seed 042\nUse a known value'));
  assert.equal(html.includes('step-body'), false);
  assert.equal(html.includes('<script>'), false);
  assert.equal((html.match(/class="step-note"/g) ?? []).length, 2);
});

test('Generated is one accessible UTC/local toggle that retains one timestamp', () => {
  const view = reportScript.buildRunHeader(
    runWith({ passed: 1, failed: 0, skipped: 0, totalMs: 8420 }, '2026-10-13T12:32:08Z'),
  );
  const button = descendantsOf(view).find(
    (node) => node.tag === 'button' && node.attributes['data-generated'] === 'true',
  );
  assert.ok(button, 'Generated is an operable header box');
  const times = (): FakeElement[] => descendantsOf(button).filter((node) => node.tag === 'time');
  assert.equal(button.attributes['aria-pressed'], 'false');
  const time = times()[0];
  assert.ok(time);
  const utc = time.textContent;
  button.dispatch('click');
  assert.equal(button.attributes['aria-pressed'], 'true');
  assert.equal(times().length, 1);
  button.dispatch('click');
  assert.equal(button.attributes['aria-pressed'], 'false');
  assert.equal(times()[0].textContent, utc);
});

test('interleaved scenario classes preserve canonical registration order', () => {
  const { rendered } = renderTestsList([
    listedScenario('first', 'N.A.First', 'First'),
    listedScenario('middle', 'N.B.Middle', 'Middle'),
    listedScenario('last', 'N.A.Last', 'Last'),
  ]);
  assert.deepEqual(rendered, ['first', 'middle', 'last']);
});

// ---- highlighting the selected band in source ----

const UNCOVERED_LOGIC = { from: 'kind:4', key: 'uncovered' };

test('the referenced statement is highlighted precisely within a source line', () => {
  const statements = source({
    path: 'C.cs',
    startLine: 234,
    text: 'A(); B(); C();',
    branches: [branch({ start: 5, length: 4, category: LOGIC, outcome: 'uncovered' })],
  });
  const nodes = descendantsOf(reportScript.buildCoverageSource([statements], UNCOVERED_LOGIC));
  const marked = withClass(nodes, 'coverage-branch-match');
  assert.equal(marked.map(codeText).join(''), 'B();');
  const target = required(
    nodes.find((node) => node.attributes['data-coverage-focus'] === 'true'),
    'the focus target',
  );
  assert.equal(target.attributes['data-source-line'], '234');
});

test('a multiline branch highlights its whole span and labels the branch line rather than the context line', () => {
  const text = 'Before();\nif (flag) {\n  B();\n}\nAfter();';
  const branchLength = text.indexOf('After') - text.indexOf('if') - 1;
  const multiline = source({
    path: 'C.cs',
    startLine: 232,
    text,
    branches: [branch({ start: text.indexOf('if'), length: branchLength, category: LOGIC, outcome: 'uncovered' })],
  });
  const nodes = descendantsOf(reportScript.buildCoverageSource([multiline], UNCOVERED_LOGIC));
  const lines = nodes.filter((node) => node.className.split(' ').includes('coverage-source-match'));
  assert.deepEqual(
    lines.map((node) => node.attributes['data-source-line']),
    ['233', '234', '235'],
  );
  assert.equal(firstWithClass(nodes, 'coverage-source-path').textContent, 'C.cs:233');
  const focus = required(
    nodes.find((node) => node.attributes['data-coverage-focus'] === 'true'),
    'the focus target',
  );
  assert.equal(focus.attributes['data-source-line'], '233');
});

test('band selection only marks the matching branch span on a shared source line', () => {
  const shared = source({
    path: 'C.cs',
    startLine: 234,
    text: 'A(); B();',
    branches: [
      branch({ start: 0, length: 4, category: ARGUMENT_CHECKS, outcome: 'uncovered' }),
      branch({ start: 5, length: 4, category: LOGIC, outcome: 'uncovered' }),
    ],
  });
  const nodes = descendantsOf(reportScript.buildCoverageSource([shared], UNCOVERED_LOGIC));
  const allText = (node: FakeElement): string =>
    descendantsOf(node)
      .map((child) => child.textContent)
      .join('');
  assert.equal(withClass(nodes, 'coverage-branch-match').map(allText).join(''), 'B();');
});
