// Unit tests for the report's views other than the step list: the coverage vocabulary, ranking and
// branch flow, the coverage tree and its source pane, the run header, the view tabs and the tests
// list.
//
// The code under test is the report template's own JavaScript. `loadTemplateSlices` (support/
// report-template.js) runs COVERAGE_VIEW_SLICES against the fake DOM in support/fake-dom.js;
// coverageViewGlobals stands in for the few report helpers those slices call but do not define.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const { FakeDocument, descendantsOf, el, svgEl } = require('./support/fake-dom.js');
const { template, loadTemplateSlices } = require('./support/report-template.js');

// The template code these tests run, in this order.
const COVERAGE_VIEW_SLICES = [
  // `shortName` and grouping scenarios by class, used by the tests list.
  { from: '    const shortName =', to: '    const collapsedGroups =' },
  // The report views: notes, coverage, the run header, the view tabs, the tests list.
  { from: 'function stepNotesHtml', to: 'function renderAll' },
];

/** The browser and report globals that the slices use but do not define. */
function coverageViewGlobals() {
  return {
    document: new FakeDocument(),
    el,
    svgEl,
    // A stand-in for the report's `esc`; unlike the real one it leaves apostrophes alone.
    esc: (value) =>
      String(value).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;'),
    fmtDur: (ms) => (ms / 1000).toFixed(2) + ' s',
    fmtGen: (iso) => iso.replace('T', ' ').replace('Z', ' UTC'),
  };
}

const reportScript = loadTemplateSlices({
  globals: coverageViewGlobals(),
  slices: COVERAGE_VIEW_SLICES,
  expose: ['COVERAGE_OUTCOMES', 'COVERAGE_REASONS'],
});
const { coverageRank, coverageCompare, coverageSegments, coverageLabels } = reportScript;
const { COVERAGE_OUTCOMES, COVERAGE_REASONS } = reportScript.exposed;

const OUTCOME_KEYS = ['covered', 'partial', 'uncovered', 'unknown'];

// Branch categories, as the report numbers them.
const ARGUMENT_CHECKS = 0;
const ERROR_HANDLING = 1;
const LOGIC = 4;

/** Arrays built inside the vm context have that realm's prototypes; copy them before deepEqual. */
const local = (value) => JSON.parse(JSON.stringify(value));

/** Every piece of text a reader or a screen reader could get from these nodes, joined. */
function visibleText(nodes) {
  return nodes
    .flatMap((node) => [node.textContent, node.title, node.attributes?.title, node.attributes?.['aria-label']])
    .filter((value) => value != null)
    .join(' ');
}

const hasClass = (node, name) => node.className.split(' ').includes(name);
const withClass = (nodes, className) => nodes.filter((node) => node.className === className);
const firstWithClass = (nodes, className) => nodes.find((node) => node.className === className);

/** A ranked item (assembly, type or method) with one branch category. */
const item = (name, counts, category = LOGIC) => ({ name, categories: [{ category, counts }] });
/** The categories list of something that has only logic branches. */
const logic = (counts) => [{ category: LOGIC, counts }];

/** The source line rows of a source pane, in order. */
function sourceLines(sources, selection = null) {
  return descendantsOf(reportScript.buildCoverageSource(sources, selection)).filter(
    (node) => node.attributes['data-source-line'],
  );
}

/** The text of the syntax spans inside `node` (the code it shows). */
function codeText(node) {
  return withSyntaxClass(descendantsOf(node))
    .map((child) => child.textContent)
    .join('');
}

const withSyntaxClass = (nodes) => nodes.filter((node) => node.className?.startsWith('coverage-syntax-'));

// ---- the coverage tree ----

/**
 * A coverage report with two assemblies. Zeta.Z.Billing has argument checks and two methods without
 * source; Alpha.A.Worker is fully covered and has one method with source.
 */
function treeView() {
  const billing = {
    assembly: 'Zeta',
    namespace: 'Z',
    name: 'Z.Billing',
    categories: [
      { category: ARGUMENT_CHECKS, counts: { inventory: 3, covered: 1, uncovered: 2 } },
      ...logic({ inventory: 7, partial: 1, uncovered: 5, unknown: 1 }),
    ],
    methods: [
      { signature: 'Z.Billing.Refund()', categories: logic({ inventory: 3, partial: 1, uncovered: 1, unknown: 1 }) },
      { signature: 'Z.Billing.Charge()', categories: logic({ inventory: 4, uncovered: 4 }) },
    ],
  };
  const runSource = { path: 'src/Worker.cs', startLine: 3, text: 'if (x) Run();', tokens: [], branches: [] };
  const worker = {
    assembly: 'Alpha',
    namespace: 'A',
    name: 'A.Worker',
    categories: logic({ inventory: 2, covered: 2 }),
    methods: [
      { signature: 'A.Worker.Run(int)', categories: logic({ inventory: 2, covered: 2 }), sources: [runSource] },
    ],
  };
  return reportScript.buildCoverageReport({
    status: 'available',
    categories: logic({ inventory: 9, covered: 2, partial: 1, uncovered: 5, unknown: 1 }),
    types: [billing, worker],
  });
}

/** A coverage report of one type N.C in assembly Api with the given methods. */
function singleTypeView(categories, methods) {
  return reportScript.buildCoverageReport({
    status: 'available',
    categories,
    types: [{ assembly: 'Api', namespace: 'N', name: 'N.C', categories, methods }],
  });
}

/** The visible tree rows, top to bottom. */
const treeRows = (view) =>
  descendantsOf(view).filter((node) => node.attributes.role === 'row' && hasClass(node, 'coverage-row'));
const rowName = (row) => firstWithClass(descendantsOf(row), 'coverage-row-name').textContent;
const rowNamed = (view, name) => treeRows(view).find((row) => rowName(row) === name);
const visibleRowNames = (view) => treeRows(view).map(rowName);
const selectedName = (view) => rowName(treeRows(view).find((row) => row.attributes['aria-selected'] === 'true'));
/** The name shown at the top of the detail pane. */
const detailName = (view) => firstWithClass(descendantsOf(view), 'coverage-preview-name').textContent;

/** Clicks the expand/collapse marker of each named row, in order. */
function toggleRows(view, ...names) {
  for (const name of names) firstWithClass(descendantsOf(rowNamed(view, name)), 'coverage-toggle').dispatch('click');
}

const select = (view, name) => rowNamed(view, name).dispatch('click');
const press = (row, key) => row.dispatch('keydown', { key });

/** The band in the branch flow whose label starts with `label`, e.g. 'Logic → Not covered'. */
function band(view, label) {
  return descendantsOf(view).find((node) => node.tag === 'path' && node.attributes['aria-label']?.startsWith(label));
}

function clearFilter(view) {
  descendantsOf(view)
    .find((node) => node.tag === 'button' && node.textContent === 'Clear filter')
    .dispatch('click');
}

const snippetChoices = (view) =>
  withClass(descendantsOf(view), 'coverage-snippet-choice').map((node) => node.textContent);

// ---- the run header ----

const GENERATED_AT = '2026-10-11T11:36:52Z';
const nodeTexts = (nodes) => nodes.map((node) => node.textContent || '').join(' ');

// ---- the outcome vocabulary and ranking ----

test('the four coverage outcomes are one shared, ordered vocabulary with an explanation per reason', () => {
  assert.deepEqual(local(COVERAGE_OUTCOMES.map((outcome) => outcome.key)), OUTCOME_KEYS);
  const labels = local(COVERAGE_OUTCOMES.map((outcome) => outcome.label));
  assert.deepEqual(labels, ['Covered', 'Partly covered', 'Not covered', "Can't tell"]);
  const reasons = Object.keys(COVERAGE_REASONS).sort();
  assert.deepEqual(reasons, ['expression', 'filter', 'library', 'shared-range', 'unresolved', 'untriggered']);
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
  const segments = coverageSegments({ inventory: 9, covered: 2, partial: 0, uncovered: 3, unknown: 4 });
  assert.deepEqual(local(segments.map((segment) => segment.key)), ['covered', 'uncovered', 'unknown']);
  assert.deepEqual(local(segments.map((segment) => segment.count)), [2, 3, 4]);
  const partialOnly = coverageSegments({ inventory: 1, partial: 1 });
  assert.deepEqual(local(partialOnly.map((segment) => segment.key)), ['partial']);
});

test('labels count covered of measurable and each other outcome', () => {
  const texts = (counts) => local(coverageLabels(counts).map((label) => label.text));
  assert.deepEqual(texts({ inventory: 10, covered: 2, partial: 1, uncovered: 3, unknown: 4 }), [
    '2 of 6 covered',
    '1 partly covered',
    '3 not covered',
    "4 can't tell",
  ]);
  assert.deepEqual(texts({ inventory: 2, unknown: 2 }), ["2 can't tell"]);
  assert.ok(coverageLabels({ inventory: 2, unknown: 2 })[0].explanation.length > 0);
});

// ---- outcomes and reasons on source lines ----

test('a check whose rejection never ran explains it from its reason, whatever its category', () => {
  const source = {
    path: 'C.cs',
    startLine: 1,
    text: 'if (s is null) throw new E();\nif (s.Length > 9) throw new IOException();\nif (a && b) A();',
    tokens: [],
    execution: [],
    branches: [
      { start: 0, length: 29, category: ARGUMENT_CHECKS, outcome: 'partial', reason: 'untriggered' },
      { start: 30, length: 41, category: ERROR_HANDLING, outcome: 'partial', reason: 'untriggered' },
      { start: 72, length: 16, category: ARGUMENT_CHECKS, outcome: 'partial', reason: null },
    ],
  };
  const lines = sourceLines([source]);
  assert.match(lines[0].title, /^Argument checks → Partly covered: .*throw never ran/);
  assert.match(lines[1].title, /^Error handling → Partly covered: .*throw never ran/);
  assert.equal(lines[2].title, 'Argument checks → Partly covered');
  const label = coverageLabels({ inventory: 2, covered: 1, partial: 1 }).find(
    (candidate) => candidate.key === 'partial',
  );
  assert.doesNotMatch(label.explanation, /invalid argument/);
});

test("an outcome the report does not know reads as can't tell", () => {
  const branch = { start: 0, length: 11, category: LOGIC, outcome: undefined, reason: null };
  const lines = sourceLines([
    { path: 'C.cs', startLine: 1, text: 'if (x) A();', tokens: [], execution: [], branches: [branch] },
  ]);
  assert.equal(lines[0].title, "Logic → Can't tell");
});

test('old-format counters render no NaN, Infinity or undefined text', () => {
  const old = { inventory: 4, decisionMeasurable: 3, complete: 1, notReached: 2, exercised: 1 };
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
  const header = reportScript.buildRunHeader({
    summary: { passed: 1, failed: 0, skipped: 0, totalMs: 1 },
    generatedAtUtc: GENERATED_AT,
    coverage: { status: 'available', categories },
  });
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
  const retiredNavigation = (node) => node.className === 'coverage-child' || node.className === 'coverage-breadcrumbs';
  assert.equal(descendantsOf(view).some(retiredNavigation), false);
  assert.equal(detailName(view), 'Whole run');
});

test('tree rows show covered of measurable logic branches, not covered and partly covered counts', () => {
  const view = treeView();
  const zeta = descendantsOf(rowNamed(view, 'Zeta'));
  const cell = (key) => firstWithClass(zeta, `coverage-cell coverage-cell-number coverage-cell-${key}`).textContent;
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
    .map((header) => descendantsOf(header).find((child) => child.tag === 'button').textContent);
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
  const scopeScore = firstWithClass(descendantsOf(view), 'coverage-scope-score');
  assert.equal(scopeScore.textContent, 'No measurable logic branches in this scope');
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
  const nodes = () => descendantsOf(view);
  select(view, 'Zeta');
  assert.equal(detailName(view), 'Zeta');
  assert.ok(
    nodes().some(
      (node) => node.className === 'coverage-scope-score' && node.textContent === '0 of 6 logic branches covered',
    ),
  );
  const kinds = withClass(nodes(), 'coverage-kind-name').map((node) => node.textContent);
  assert.deepEqual(kinds, ['Argument checks · 3 branches', 'Logic · 7 branches']);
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
  const isExpanded = (name) => rowNamed(view, name).attributes['aria-expanded'];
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
function columnHeader(view, label) {
  const hasButton = (header) =>
    descendantsOf(header).some((child) => child.tag === 'button' && child.textContent === label);
  return descendantsOf(view).find((node) => node.attributes.role === 'columnheader' && hasButton(node));
}

function clickSortButton(view, label) {
  descendantsOf(columnHeader(view, label))
    .find((node) => node.tag === 'button')
    .dispatch('click');
}

test('column headers sort each level and a second click reverses the order', () => {
  const view = treeView();
  const sortOrder = (label) => columnHeader(view, label).attributes['aria-sort'];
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
  const nodes = () => descendantsOf(view);
  const findSplitter = () => nodes().find((node) => node.attributes['aria-label'] === 'Tree width');
  assert.equal(nodes().filter((node) => node.attributes.role === 'separator').length, 1);
  const splitter = findSplitter();
  const start = Number(splitter.attributes['aria-valuenow']);

  splitter.dispatch('keydown', { key: 'ArrowRight' });
  assert.equal(splitter.attributes['aria-valuenow'], String(start + 2));
  const findings = firstWithClass(nodes(), 'coverage-findings');
  assert.equal(findings.style.getPropertyValue('--coverage-list-size'), start + 2 + '%');

  toggleRows(view, 'Zeta');
  select(view, 'Zeta');
  assert.equal(findSplitter(), splitter);
  assert.equal(splitter.attributes['aria-valuenow'], String(start + 2));
});

// ---- the branch flow and filtering by band ----

test('a selected scope shows its branch flow and a selected method does not', () => {
  const view = treeView();
  const charts = () => descendantsOf(view).filter((node) => node.tag === 'svg');
  assert.equal(charts().length, 1);
  assert.match(charts()[0].attributes['aria-label'], /Logic: 9/);
  select(view, 'Zeta');
  assert.equal(charts().length, 1);
  assert.match(charts()[0].attributes['aria-label'], /Argument checks: 3\. Logic: 7/);
  toggleRows(view, 'Alpha', 'A', 'Worker');
  select(view, 'Run(…)');
  assert.equal(charts().length, 0);
});

/** Is the "filtered by" notice above the tree showing `label`? */
function treeFilterShows(view, label) {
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

/** A one-line logic source snippet in C.cs whose whole text is one branch with `outcome`. */
function snippet(text, startLine, outcome, extra = {}) {
  const branch = { start: 0, length: text.length, category: LOGIC, outcome, ...extra.branch };
  return { path: 'C.cs', startLine, text, tokens: [], branches: [branch], ...extra.source };
}

test('under a band a method shows only the snippets with branches in that band', () => {
  const categories = logic({ inventory: 2, uncovered: 2 });
  const sources = [snippet('if (other) Skip();', 10, 'covered'), snippet('if (large) Skip();', 20, 'uncovered')];
  const view = singleTypeView(categories, [{ signature: 'N.C.Large()', categories, sources }]);
  band(view, 'Logic → Not covered').dispatch('click');
  toggleRows(view, 'Api', 'N', 'C');
  select(view, 'Large()');
  assert.deepEqual(snippetChoices(view), ['C.cs:20']);
  assert.ok(descendantsOf(view).some((node) => node.className === 'coverage-branch-match'));
});

test('a partly covered band filters methods and snippets by the branch outcome', () => {
  const categories = logic({ inventory: 3, partial: 1, uncovered: 1, unknown: 1 });
  const withExecution = (text, line, outcome, reason = null) =>
    snippet(text, line, outcome, { branch: { reason }, source: { execution: [] } });
  const sources = [
    withExecution('if (a) A();', 10, 'uncovered'),
    withExecution('if (b) B();', 20, 'partial'),
    withExecution('x ?? y', 30, 'unknown', 'expression'),
  ];
  const view = singleTypeView(categories, [{ signature: 'N.C.Mixed()', categories, sources }]);
  band(view, 'Logic → Partly covered').dispatch('click');
  toggleRows(view, 'Api', 'N', 'C');
  select(view, 'Mixed()');
  assert.deepEqual(snippetChoices(view), ['C.cs:20']);

  // In the source pane, only the line with a partly covered branch matches the band.
  const twoLines = {
    path: 'C.cs',
    startLine: 1,
    text: 'A();\nB();',
    tokens: [],
    execution: [],
    branches: [
      { start: 0, length: 4, category: LOGIC, outcome: 'uncovered' },
      { start: 5, length: 4, category: LOGIC, outcome: 'partial' },
    ],
  };
  const panel = descendantsOf(reportScript.buildCoverageSource([twoLines], { from: 'kind:4', key: 'partial' }));
  const matching = panel.filter((node) => node.className?.split(' ').includes('coverage-source-match'));
  assert.deepEqual(
    matching.map((node) => node.attributes['data-source-line']),
    ['2'],
  );
});

test('a source line names each branch outcome and explains why an unknown one cannot be told', () => {
  const source = {
    path: 'C.cs',
    startLine: 1,
    text: 'catch (E e) when (Check(e)) { }\nif (x) A();',
    tokens: [],
    execution: [],
    branches: [
      { start: 0, length: 31, category: ERROR_HANDLING, outcome: 'unknown', reason: 'filter' },
      { start: 32, length: 11, category: LOGIC, outcome: 'covered', reason: null },
    ],
  };
  const lines = sourceLines([source]);
  assert.equal(lines[0].title, "Error handling → Can't tell: " + COVERAGE_REASONS.filter);
  assert.equal(lines[1].title, 'Logic → Covered');
});

/** Sum of `count` over the links that satisfy `predicate`. */
const linkTotal = (flow, predicate) => flow.links.filter(predicate).reduce((sum, link) => sum + link.count, 0);

test('branch flow conserves counts from each kind to at most the four outcomes, in order', () => {
  const flow = reportScript.coverageFlow([
    { category: LOGIC, counts: { inventory: 10, covered: 2, partial: 3, uncovered: 2, unknown: 3 } },
    { category: ARGUMENT_CHECKS, counts: { inventory: 3, covered: 1, unknown: 2 } },
    { category: ERROR_HANDLING, counts: { inventory: 2, unknown: 2 } },
    { category: null, counts: { inventory: 2, uncovered: 2 } },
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
  assert.equal(flow.nodes.find((node) => node.id === 'outcome:unknown').count, 7);
  assert.equal(flow.nodes.find((node) => node.id === 'kind:null').count, 2);
});

test('branch flow omits outcomes nothing reached', () => {
  const flow = reportScript.coverageFlow([{ category: 2, counts: { inventory: 4, partial: 1, unknown: 3 } }]);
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
  const source = {
    path: 'Finance.cs',
    startLine: 12,
    notExecutedLines: [12],
    text: 'if (flag) return "<script>";',
    tokens: [
      { start: 0, length: 2, kind: 'keyword' },
      { start: 17, length: 8, kind: 'string' },
    ],
    branches: [{ start: 0, length: 25, category: LOGIC, outcome: 'uncovered' }],
  };
  const method = { signature: 'N.Finance.Calculate()', categories, sources: [source] };
  const view = reportScript.buildCoverageReport({
    status: 'available',
    categories,
    types: [{ assembly: 'Api', namespace: 'N', name: 'N.Finance', categories, methods: [method] }],
  });
  toggleRows(view, 'Api', 'N', 'Finance');
  select(view, 'Calculate()');
  const nodes = descendantsOf(view);
  assert.ok(nodes.some((node) => node.className === 'coverage-source'));
  assert.ok(nodes.some((node) => node.className?.includes('coverage-source-missed')));
  assert.ok(nodes.some((node) => node.textContent === '12'));
  assert.ok(nodes.some((node) => node.className === 'coverage-syntax-keyword' && node.textContent === 'if'));
  assert.ok(nodes.some((node) => node.className?.includes('coverage-source-match')));
  assert.equal(
    nodes.some((node) => node.tag === 'script'),
    false,
  );
});

test('snippet choices switch one source pane and the choice survives reselecting the method', () => {
  const categories = (count) => logic({ inventory: count, uncovered: count });
  const view = singleTypeView(categories(3), [
    { signature: 'N.C.Small()', categories: categories(1), sources: [snippet('if (small) Skip();', 10, 'uncovered')] },
    {
      signature: 'N.C.Large()',
      categories: categories(2),
      sources: [snippet('if (large) Skip();', 20, 'uncovered'), snippet('if (other) Skip();', 30, 'uncovered')],
    },
  ]);
  const nodes = () => descendantsOf(view);
  const shownCode = () => codeText(view);
  const sourcePaneCount = () => withClass(nodes(), 'coverage-source-code').length;

  toggleRows(view, 'Api', 'N', 'C');
  select(view, 'Large()');
  assert.equal(sourcePaneCount(), 1);
  assert.match(shownCode(), /large/);
  assert.doesNotMatch(shownCode(), /other|small/);

  nodes()
    .find((node) => node.className === 'coverage-snippet-choice' && node.textContent.includes(':30'))
    .dispatch('click');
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
      methods: [{ signature: 'Business.Outer.Inner.Calculate()', categories: halfCovered }],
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
      categories: [{ category: ARGUMENT_CHECKS, counts: { inventory: 1, unknown: 1 } }],
      methods: [],
    },
  ]);
  assert.equal(tree.children.length, 2);
  const assembly = tree.children.find((node) => node.name === 'Api');
  assert.equal(assembly.children.length, 1);
  assert.equal(assembly.children[0].name, 'Business');
  assert.equal(assembly.children[0].children[0].name, 'Outer.Inner');
  assert.equal(coverageRank(assembly, LOGIC).fraction, 0.1);
  assert.equal(assembly.categories[0].counts.inventory, 10);
  const method = assembly.children[0].children[0].children[0];
  assert.equal(method.level, 'method');
  assert.equal(method.categories[0].counts.covered, 1);
  assert.equal(tree.children[1].children[0].name, '(global namespace)');
});

test('missing namespace metadata is explicit and never inferred from nested type names', () => {
  const tree = reportScript.coverageHierarchy([
    { assembly: 'Api', name: 'Business.Outer.Inner', categories: [], methods: [] },
  ]);
  assert.equal(tree.children[0].children[0].name, '(namespace unavailable)');
});

// ---- execution marks ----

test('execution ranges distinguish statements on one line and preserve uncovered context', () => {
  const source = {
    path: 'C.cs',
    startLine: 1,
    text: 'A(); B(); // note',
    tokens: [{ start: 10, length: 7, kind: 'comment' }],
    branches: [],
    execution: [
      { start: 0, length: 4, state: 'executed' },
      { start: 5, length: 4, state: 'missed' },
    ],
  };
  const nodes = descendantsOf(reportScript.buildCoverageSource([source], null));
  assert.ok(nodes.some((node) => node.className === 'coverage-execution-executed' && node.title === 'Executed'));
  assert.ok(nodes.some((node) => node.className === 'coverage-execution-missed' && node.title === 'Not executed'));
  assert.ok(nodes.some((node) => node.className === 'coverage-syntax-comment' && node.textContent === '// note'));
});

test('path counts show frequencies without guessing semantic arm labels', () => {
  const branch = { start: 0, length: 14, category: LOGIC, outcome: 'partial', pathHits: [2, 3917] };
  const source = { path: 'C.cs', startLine: 1, text: 'if (flag) A();', tokens: [], branches: [branch] };
  const view = reportScript.buildCoverageSource([source], null);
  const labels = withClass(descendantsOf(view), 'coverage-path-hits')
    .map((node) => node.textContent)
    .join('');
  assert.match(labels, /2\/3,919/);
  assert.match(labels, /0\.05%/);
  assert.match(labels, /3,917\/3,919/);
  assert.doesNotMatch(labels, /true|false|then|else/);
});

test('specific arm execution overrides enclosing mixed expression evidence', () => {
  const source = {
    path: 'C.cs',
    startLine: 1,
    text: 'b ? Yes() : No()',
    tokens: [],
    branches: [],
    execution: [
      { start: 0, length: 16, state: 'partial' },
      { start: 0, length: 1, state: 'executed' },
      { start: 4, length: 5, state: 'missed' },
      { start: 12, length: 4, state: 'executed' },
    ],
  };
  const marks = descendantsOf(reportScript.buildCoverageSource([source], null)).filter((node) =>
    node.className?.startsWith('coverage-execution-'),
  );
  const marked = (state, text) =>
    marks.some((node) => node.className === `coverage-execution-${state}` && node.children[0].textContent === text);
  assert.ok(marked('executed', 'b'));
  assert.ok(marked('missed', 'Yes()'));
  assert.ok(marked('executed', 'No()'));
  assert.ok(marks.some((node) => node.className === 'coverage-execution-partial'));
});

// ---- the run header ----

test('compact run header keeps summary and measured logic score inline', () => {
  const view = reportScript.buildRunHeader({
    summary: { passed: 4, failed: 1, skipped: 2, totalMs: 3210 },
    generatedAtUtc: GENERATED_AT,
    coverage: {
      status: 'available',
      categories: [
        { category: ARGUMENT_CHECKS, counts: { inventory: 99, covered: 99 } },
        { category: LOGIC, counts: { inventory: 5, covered: 1, partial: 1, uncovered: 1, unknown: 2 } },
      ],
    },
  });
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
const COVERAGE_WITHOUT_SCORE = [
  { status: 'pending', branchPaths: { covered: 5, total: 5 }, categories: logic({ inventory: 5, covered: 5 }) },
  { status: 'available', categories: logic({ inventory: 5, unknown: 5 }) },
  { status: 'available', categories: logic({ decisionMeasurable: 3, complete: 1 }) },
];

/** The nodes of a run header for an empty run with this coverage. */
function emptyRunHeaderNodes(coverage) {
  const summary = { passed: 0, failed: 0, skipped: 0, totalMs: 0 };
  return descendantsOf(reportScript.buildRunHeader({ summary, generatedAtUtc: GENERATED_AT, coverage }));
}

/** No header text shows a broken or invented number. */
function assertNoInventedNumbers(nodes) {
  assert.equal(
    nodes.some((node) => /NaN|Infinity|undefined|100%|0%/.test(node.textContent || '')),
    false,
  );
}

test('header without coverage has no logic score box', () => {
  const nodes = emptyRunHeaderNodes(undefined);
  assertNoInventedNumbers(nodes);
  assert.equal(withClass(nodes, 'summary-score').length, 0);
});

test('header does not invent a logic score without measurable branches', () => {
  for (const coverage of COVERAGE_WITHOUT_SCORE) {
    const nodes = emptyRunHeaderNodes(coverage);
    assertNoInventedNumbers(nodes);
    // The score box is there and shows a dash.
    const score = firstWithClass(nodes, 'summary-score');
    assert.ok(score, JSON.stringify(coverage));
    assert.equal(firstWithClass(descendantsOf(score), 'summary-number').textContent, '—');
    assert.doesNotMatch(score.title, /NaN|Infinity|undefined|excluded/);
  }
});

test('run header exposes pass or fail state for the logo', () => {
  for (const failed of [0, 1]) {
    const summary = { passed: 4, failed, skipped: 0, totalMs: 10 };
    const view = reportScript.buildRunHeader({ summary, generatedAtUtc: GENERATED_AT });
    assert.equal(view.attributes['data-run-status'], failed ? 'fail' : 'pass');
  }
});

// ---- collection notes ----

/** The text of a <summary> element: its non-empty text nodes joined by spaces. */
const summaryText = (summary) =>
  descendantsOf(summary)
    .map((node) => node.textContent)
    .filter(Boolean)
    .join(' ');

test('coverage notes fold into the reported source caption and count warnings', () => {
  const categories = logic({ inventory: 1, covered: 1 });
  const types = [{ assembly: 'Api', namespace: 'N', name: 'N.C', categories, methods: [] }];
  const coverageWith = (diagnostics) =>
    descendantsOf(reportScript.buildCoverageReport({ status: 'available', categories, types, diagnostics }));
  const nodes = coverageWith([
    'Source scope: runtime dependencies of Tests',
    'Tests: excluded by coverage settings',
    'Api: compilation has errors; all outcomes remain unverified',
  ]);
  const retiredLayout = (node) =>
    node.className === 'coverage-counts' || node.className === 'coverage-diagnostics' || node.tag === 'table';
  assert.equal(nodes.some(retiredLayout), false);
  assert.equal(
    nodes.some((node) => node.textContent === 'Collection details'),
    false,
  );
  const details = nodes.find((node) => node.tag === 'details' && node.className === 'coverage-collection');
  assert.ok(details);
  assert.equal(details.attributes.open, undefined);
  const summary = details.children[0];
  assert.equal(summary.tag, 'summary');
  assert.equal(summaryText(summary), 'Reported source: 1 assembly · 1 warning');
  const notes = descendantsOf(details).filter((node) => node.tag === 'p');
  assert.deepEqual(
    notes.map((node) => node.className),
    ['coverage-caption', 'coverage-caption', 'coverage-caption coverage-warning'],
  );
  assert.ok(nodes.some((node) => node.className === 'coverage-explorer'));

  const plain = coverageWith(['Source scope: runtime dependencies of Tests']);
  assert.equal(summaryText(plain.find((node) => node.tag === 'summary')), 'Reported source: 1 assembly');
  const none = coverageWith(undefined);
  assert.equal(
    none.some((node) => node.tag === 'details'),
    false,
  );
  assert.ok(
    none.some((node) => node.className === 'coverage-caption' && node.textContent === 'Reported source: 1 assembly'),
  );
});

// ---- view tabs and the tests list ----

const buttonsIn = (node) => descendantsOf(node).filter((child) => child.tag === 'button');

test('report tabs build each view once and preserve its existing DOM when switching', () => {
  const tabs = el('nav');
  const changes = [];
  const builds = { tests: 0, coverage: 0 };
  const tests = el('div');
  const coverage = el('div');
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
        return coverage;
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
  assert.equal(descendantsOf(app).find((node) => node.id === 'report-view-tests').hidden, false);
  assert.equal(descendantsOf(app).find((node) => node.id === 'report-view-coverage').hidden, true);
  assert.equal(testsTab.attributes['aria-selected'], 'true');
  assert.equal(changes.at(-1), 'tests');
});

/** A scenario of class `methodName`'s type, for the tests list. */
const listedScenario = (scenarioId, methodName, displayName, status = 'passed') => ({
  scenarioId,
  methodName,
  displayName,
  status,
  durationMs: 1,
  steps: [],
});

/** Builds the tests list and returns it with the ids of the scenarios it rendered, in order. */
function renderTestsList(scenarios) {
  const rendered = [];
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
    descendantsOf(app).some((node) => node.className?.includes('tests-sidebar')),
    false,
  );
});

test('tests-only reports have an operable Tests tab and empty-run state', () => {
  const tabs = el('nav');
  const emptyRun = () =>
    reportScript.buildTestsReport({ scenarios: [] }, () => {
      throw new Error('empty run');
    });
  const app = reportScript.buildReportViews(
    [{ key: 'tests', label: 'Tests', build: emptyRun }],
    tabs,
    () => {},
    'tests',
  );
  assert.equal(buttonsIn(tabs).length, 1);
  assert.ok(descendantsOf(app).some((node) => node.textContent === 'No scenarios in this run.'));
});

test('outcome chart exposes counts and filters by clicking a status', () => {
  const selected = [];
  const statuses = [{ status: 'passed' }, { status: 'passed' }, { status: 'failed' }, { status: 'skipped' }];
  const chart = reportScript.buildScenarioOutcomes(statuses, 'all', (key) => selected.push(key));
  const nodes = descendantsOf(chart);
  const button = (label) => nodes.find((node) => node.tag === 'button' && node.attributes['aria-label'] === label);
  assert.ok(nodes.some((node) => node.tag === 'svg'));
  button('Failed: 1 scenario').dispatch('click');
  assert.deepEqual(selected, ['failed']);
  assert.ok(nodes.some((node) => node.attributes['aria-label'] === 'Passed: 2 scenarios'));
  button('All: 4 scenarios').dispatch('click');
  assert.deepEqual(selected, ['failed', 'all']);
});

test('header summary buttons contain separate logic and collector totals and control the views', () => {
  const header = reportScript.buildRunHeader({
    summary: { passed: 4, failed: 1, skipped: 2, totalMs: 3000 },
    generatedAtUtc: GENERATED_AT,
    coverage: {
      status: 'available',
      branchPaths: { covered: 9, total: 16 },
      categories: logic({ inventory: 3, covered: 1, uncovered: 2 }),
    },
  });
  const nodes = descendantsOf(header);
  const sectionButton = (view) => nodes.find((node) => node.tag === 'button' && node.dataset.view === view);
  const tests = sectionButton('tests');
  const coverage = sectionButton('coverage');
  assert.ok(tests);
  assert.ok(coverage);
  assert.match(nodeTexts(descendantsOf(tests)), /Scenarios.*Passed.*4.*Failed.*1.*Skipped.*2/);
  assert.match(nodeTexts(descendantsOf(coverage)), /Coverage.*Logical.*33%.*Total.*56%/);

  // The header's section buttons become the view tabs.
  const changes = [];
  const tabHost = nodes.find((node) => node.id === 'report-tabs');
  const views = [
    { key: 'tests', label: 'Tests', build: () => el('div') },
    { key: 'coverage', label: 'Coverage', build: () => el('div') },
  ];
  reportScript.buildReportViews(views, tabHost, (key) => changes.push(key), 'tests');
  coverage.dispatch('click');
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
  assert.equal((html.match(/class="step-note"/g) || []).length, 2);
});

test('Generated is one accessible UTC/local toggle that retains one timestamp', () => {
  const view = reportScript.buildRunHeader({
    summary: { passed: 1, failed: 0, skipped: 0, totalMs: 8420 },
    generatedAtUtc: '2026-10-13T12:32:08Z',
  });
  const button = descendantsOf(view).find(
    (node) => node.tag === 'button' && node.attributes['data-generated'] === 'true',
  );
  const times = () => descendantsOf(button).filter((node) => node.tag === 'time');
  assert.ok(button, 'Generated is an operable header box');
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
  const source = {
    path: 'C.cs',
    startLine: 234,
    text: 'A(); B(); C();',
    tokens: [],
    execution: [],
    branches: [{ start: 5, length: 4, category: LOGIC, outcome: 'uncovered' }],
  };
  const nodes = descendantsOf(reportScript.buildCoverageSource([source], UNCOVERED_LOGIC));
  const marked = withClass(nodes, 'coverage-branch-match');
  assert.equal(marked.map(codeText).join(''), 'B();');
  const target = nodes.find((node) => node.attributes['data-coverage-focus'] === 'true');
  assert.equal(target.attributes['data-source-line'], '234');
});

test('a multiline branch highlights its whole span and labels the branch line rather than the context line', () => {
  const text = 'Before();\nif (flag) {\n  B();\n}\nAfter();';
  const branchLength = text.indexOf('After') - text.indexOf('if') - 1;
  const source = {
    path: 'C.cs',
    startLine: 232,
    text,
    tokens: [],
    execution: [],
    branches: [{ start: text.indexOf('if'), length: branchLength, category: LOGIC, outcome: 'uncovered' }],
  };
  const nodes = descendantsOf(reportScript.buildCoverageSource([source], UNCOVERED_LOGIC));
  const lines = nodes.filter((node) => node.className?.split(' ').includes('coverage-source-match'));
  assert.deepEqual(
    lines.map((node) => node.attributes['data-source-line']),
    ['233', '234', '235'],
  );
  assert.equal(firstWithClass(nodes, 'coverage-source-path').textContent, 'C.cs:233');
  const focus = nodes.find((node) => node.attributes['data-coverage-focus'] === 'true');
  assert.equal(focus.attributes['data-source-line'], '233');
});

test('band selection only marks the matching branch span on a shared source line', () => {
  const source = {
    path: 'C.cs',
    startLine: 234,
    text: 'A(); B();',
    tokens: [],
    execution: [],
    branches: [
      { start: 0, length: 4, category: ARGUMENT_CHECKS, outcome: 'uncovered' },
      { start: 5, length: 4, category: LOGIC, outcome: 'uncovered' },
    ],
  };
  const nodes = descendantsOf(reportScript.buildCoverageSource([source], UNCOVERED_LOGIC));
  const allText = (node) =>
    descendantsOf(node)
      .map((child) => child.textContent || '')
      .join('');
  assert.equal(withClass(nodes, 'coverage-branch-match').map(allText).join(''), 'B();');
});
