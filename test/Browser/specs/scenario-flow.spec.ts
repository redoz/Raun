// The step flow inside a scenario card: every step on one shared timing axis, nested if/switch
// branches that fold, prerequisites named on demand, compiler plumbing (value merges, pattern
// bindings) kept out of sight unless it failed, join guides from prerequisites to the step that
// waited for them, and the switch that hides timing.
//
// Most checks use small hand-made scenarios (support/scenario-builder.ts) so that the timing and
// branch shape is known exactly; the rest use real scenarios from the sample run.
import type { Locator, Page } from '@playwright/test';
import { test, expect, saveScreenshot, type OpenReport } from '../support/fixtures.ts';
import { expectNear, expectNoHorizontalPageScroll } from '../support/layout.ts';
import { stepAnimationSettled, nextFrames, type ScenarioCard } from '../support/report-page.ts';
import { SAMPLE, scenarioNamed } from '../support/sample-scenarios.ts';
import { defined } from '../support/resource-matrix.ts';
import { buildStep, buildScenario, reportWith, inArm, notTaken } from '../support/scenario-builder.ts';
import type { ReportModel, ReportScenario, ReportStep } from '../support/report-model.ts';

test.use({ viewport: { width: 1200, height: 1100 } });

const DESKTOP = { width: 1200, height: 1100 };
const PHONE = { width: 390, height: 1000 };

// ---------------------------------------------------------------------------------------------
// Hand-made scenarios. Times are in ms of a 1000 ms scenario, so 100 ms is 10% along the axis.

/**
 * A booking whose registration (step 1) is an if/else. Its if arm holds a switch (step 3) with a
 * taken case (4) and an untaken default (5); the else arm (6) was not taken. Step 2 runs in
 * parallel with 1, and step 7 joins the switch's case with step 2.
 */
const nestedBookingFlow = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    steps: [
      { index: 0, name: 'Given the database is ready', startMs: 0, durationMs: 100 },
      {
        index: 1,
        name: 'Given Jane is registered',
        startMs: 100,
        durationMs: 200,
        after: [0],
        arms: ['if (priority)', 'else'],
      },
      { index: 2, name: 'Given slot 01 is available', startMs: 100, durationMs: 400, after: [0] },
      {
        index: 3,
        name: 'When checking eligibility',
        startMs: 300,
        durationMs: 100,
        after: [1],
        inside: [inArm(1, 0)],
        arms: ['case Eligible', 'default'],
      },
      {
        index: 4,
        name: 'When approving Jane',
        startMs: 400,
        durationMs: 100,
        after: [3],
        inside: [inArm(1, 0), inArm(3, 0)],
      },
      { index: 5, name: 'When refusing Jane', after: [3], inside: [inArm(1, 0), inArm(3, 1)], ...notTaken('default') },
      { index: 6, name: 'When using standard booking', after: [1], inside: [inArm(1, 1)], ...notTaken('else') },
      { index: 7, name: 'When booking Jane', startMs: 500, durationMs: 500, after: [4, 2] },
    ],
  });

/**
 * Branches whose headings must read well: an if/else on step 0 (which has a log), and a switch on
 * step 3 whose taken case binds a value through plumbing step 4.
 */
const readableBranches = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    scenarioId: 'readable-branches',
    steps: [
      {
        index: 0,
        name: 'Given Alice is a priority case',
        startMs: 0,
        durationMs: 100,
        arms: ['if', 'else'],
        logMessages: [{ text: 'Evaluated the priority condition' }],
      },
      { index: 1, name: 'When booking urgently', startMs: 100, durationMs: 100, after: [0], inside: [inArm(0, 0)] },
      { index: 2, name: 'When booking normally', after: [0], inside: [inArm(0, 1)], ...notTaken('else') },
      {
        index: 3,
        name: 'When trying to book',
        startMs: 200,
        durationMs: 100,
        arms: ['case Waitlisted waitlisted', 'case not null', 'default'],
      },
      {
        index: 4,
        name: '«case Waitlisted waitlisted»',
        startMs: 300,
        after: [3],
        inside: [inArm(3, 0)],
        isBranchBinding: true,
      },
      {
        index: 5,
        name: 'Then Jane is on the waitlist',
        startMs: 300,
        durationMs: 100,
        after: [4],
        inside: [inArm(3, 0)],
      },
      { index: 6, name: 'Then a value was returned', after: [3], inside: [inArm(3, 1)], ...notTaken('case not null') },
      { index: 7, name: 'Then nothing matched', after: [3], inside: [inArm(3, 2)], ...notTaken('default') },
    ],
  });

/** Step 1 is the compiler's plumbing that merges a branch value; step 2 consumes it. */
const mergedValue = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    scenarioId: 'merged-value',
    steps: [
      { index: 0, name: 'When booking Alice', startMs: 0, durationMs: 100 },
      { index: 1, name: '«merge appointment»', startMs: 100, after: [0], isValueMerge: true },
      { index: 2, name: 'Then Alice has an appointment', startMs: 100, durationMs: 50, after: [1] },
    ],
  });

/** An if inside an if; the inner condition carries a custom phase prefix ('Eventually'). */
const nestedIf = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    scenarioId: 'nested-if',
    steps: [
      { index: 0, name: 'Given the patient is eligible', startMs: 0, durationMs: 10, arms: ['if', 'else'] },
      {
        index: 1,
        name: 'Eventually the slot is ready',
        startMs: 10,
        durationMs: 10,
        after: [0],
        inside: [inArm(0, 0)],
        phase: 'Eventually',
        arms: ['if', 'else'],
      },
      { index: 2, name: 'When booking', startMs: 20, durationMs: 10, after: [1], inside: [inArm(0, 0), inArm(1, 0)] },
      {
        index: 3,
        name: 'Then the slot is unavailable',
        after: [1],
        inside: [inArm(0, 0), inArm(1, 1)],
        ...notTaken('else'),
      },
      { index: 4, name: 'Then the patient is ineligible', after: [0], inside: [inArm(0, 1)], ...notTaken('else') },
    ],
  });

/** Step 0 has a note long enough to wrap, a log and an attachment. */
const stepWithEvidence = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    steps: [
      {
        index: 0,
        name: 'Given a patient exists',
        startMs: 0,
        durationMs: 100,
        notes: [
          'A long note belongs to the step summary and wraps onto more than one line when the available width is narrow.\nA second line remains part of the same summary.',
        ],
        logMessages: [{ text: 'Detailed evidence stays outside the timing background.' }],
        attachments: [{ name: 'response.txt', value: 'A captured response' }],
      },
      { index: 1, name: 'Then the patient is ready', startMs: 100, durationMs: 50, after: [0] },
      {
        index: 2,
        name: 'Release the world',
        startMs: 150,
        durationMs: 3.9,
        isLifecycle: true,
        isTeardown: true,
        notes: ['Cleanup completed'],
        logMessages: [{ text: 'Disposed world' }],
      },
    ],
  });

/**
 * Step 2 waited: both prerequisites were done by 300 ms (the release, 30% along the axis), but it
 * only started at 600 ms.
 */
const QUEUED_RELEASE = 0.3;
const queuedJoin = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    scenarioId: 'queued',
    displayName: 'Queued join',
    steps: [
      { index: 0, name: 'Given the database is ready', startMs: 0, durationMs: 200 },
      { index: 1, name: 'Given Jane is registered', startMs: 0, durationMs: 300 },
      { index: 2, name: 'When booking Jane', startMs: 600, durationMs: 200, after: [0, 1] },
    ],
  });

// ---------------------------------------------------------------------------------------------
// Real scenarios from the sample run (support/sample-scenarios.ts names them).

const setupStepOf = (scenario: ReportScenario): ReportStep | undefined =>
  scenario.steps.find((step) => step.isLifecycle && step.displayName === 'Setup');

/** The Setup step of `scenario`; throws when there is none. */
function setupStepIn(scenario: ReportScenario): ReportStep {
  const setup = setupStepOf(scenario);
  if (!setup) throw new Error(`'${scenario.displayName}' has no Setup step`);
  return setup;
}

function resourceIdOf(scenario: ReportScenario, type: string): string | null {
  const resource = scenario.resources.find((candidate) => candidate.type === type);
  if (!resource) throw new Error(`'${scenario.displayName}' has no ${type} resource`);
  return resource.id;
}

/** Whether `step` is a passed step inside a branch that has logs. */
const isBranchStepWithLogs = (step: ReportStep): boolean =>
  (step.guards?.length ?? 0) > 0 && step.status === 'passed' && step.logMessages.length > 0;

/** The first step of `scenario` matching `predicate`; throws (naming `what`) when there is none. */
function stepWhere(scenario: ReportScenario, what: string, predicate: (step: ReportStep) => boolean): ReportStep {
  const step = scenario.steps.find(predicate);
  if (!step) throw new Error(`'${scenario.displayName}' has no ${what}`);
  return step;
}

// ---------------------------------------------------------------------------------------------
// Helpers.

const stepRow = (page: Page, stepId: string) => page.locator(`[data-step="${stepId}"]`);
const branchToggle = (page: Page, condition: number, arm: number) =>
  page.locator(`.flow-branch[data-condition="${condition}"][data-arm="${arm}"] > .flow-heading button`);

/** Opens a report holding only `scenario`, expands its card and returns the card. */
async function showScenario(
  openReport: OpenReport,
  sample: ReportModel,
  scenario: ReportScenario,
  { query = '' }: { query?: string } = {},
): Promise<ScenarioCard> {
  const report = await openReport({ model: reportWith(sample, scenario), query });
  const card = report.card(scenario.displayName);
  await card.open();
  return card;
}

/** The text directly inside an element, without its child elements (a branch label without glyphs). */
const ownText = (locator: Locator): Promise<string> =>
  locator.evaluate((element: HTMLElement) =>
    [...element.childNodes]
      .filter((node) => node.nodeType === Node.TEXT_NODE)
      .map((node) => node.textContent ?? '')
      .join('')
      .trim(),
  );

/** The border box of the one element `locator` matches; throws when it is not rendered. */
async function boundingBoxOf(locator: Locator): Promise<{ x: number; y: number; width: number; height: number }> {
  const bounds = await locator.boundingBox();
  if (!bounds) throw new Error(`${locator.toString()} is not rendered`);
  return bounds;
}

/** Asserts that `value` is truthy, and narrows its type for the code that follows. */
function expectTruthy<T>(value: T | null | undefined, message: string): NonNullable<T> {
  expect(value, message).toBeTruthy();
  if (value === null || value === undefined) throw new Error(message);
  return value;
}

/** Asserts that `value` is not null, and narrows its type for the code that follows. */
function expectNotNull<T>(value: T | null, message: string): T {
  expect(value, message).not.toBeNull();
  if (value === null) throw new Error(message);
  return value;
}

/**
 * Each branch level indents its rows by INDENT_PER_DEPTH: the status mark, the fold chevron, and
 * a branch heading (which sits at its parent's level, where its rows' controls start). The gap
 * between status mark and title stays the same at every depth.
 */
async function expectBranchIndentation(page: Page): Promise<void> {
  const rows = await stepIndentation(page);
  const topLevel = expectTruthy(
    rows.find((row) => row.depth === 0),
    'a top-level step row is shown',
  );
  const topLevelChevron = rows.find(
    (row): row is StepIndentation & { chevronLeft: number } => row.depth === 0 && row.chevronLeft !== null,
  );

  const headings = await branchHeadingIndentation(page);
  expect(headings.length, 'some branch headings are shown').toBeGreaterThan(0);
  for (const heading of headings) {
    const expected = topLevel.controlLeft + heading.depth * INDENT_PER_DEPTH;
    expectNear(heading.left, expected, { under: 1 }, 'Branch heading stays at its parent indentation level');
  }
  for (const row of rows) {
    const expectedLeft = topLevel.left + row.depth * INDENT_PER_DEPTH;
    expectNear(row.left, expectedLeft, { under: 1 }, 'Status squircle follows each branch indentation level');
    expectNear(row.gap, topLevel.gap, { under: 1 }, 'Status and title keep their normal spacing at every depth');
    if (row.chevronLeft === null) continue;
    const reference = expectTruthy(topLevelChevron, 'a top-level row has a chevron to compare with');
    const expectedChevron = reference.chevronLeft + row.depth * INDENT_PER_DEPTH;
    expectNear(
      row.chevronLeft,
      expectedChevron,
      { under: 1 },
      'Step chevron follows the same indentation as its status',
    );
  }
}

/**
 * Every visible title row has a timing track that covers the row's background exactly: within
 * 1px on each edge.
 */
function expectTimingFillsRowBackgrounds(rows: TrackBackground[]): void {
  expect(rows.length, 'some step title rows are visible').toBeGreaterThan(0);
  for (const { step, track: maybeTrack, background } of rows) {
    const track = expectNotNull(maybeTrack, `${step ?? '?'} has a timing track`);
    for (const edge of ['left', 'right', 'top', 'bottom'] as const) {
      expectNear(
        track[edge],
        background[edge],
        { under: 1 },
        `Timing fills the title-row background of ${step} (${edge})`,
      );
    }
  }
}

/** Every visible title row's timing track ends before its first matrix cell (0.1px tolerance). */
function expectTimingStopsBeforeMatrix(rows: TrackBesideMatrix[]): void {
  expect(rows.length, 'some step title rows are visible').toBeGreaterThan(0);
  for (const { step = '?', trackRight, firstCellLeft } of rows) {
    const cellLeft = expectNotNull(firstCellLeft, `${step} has a visible matrix cell`);
    expect(trackRight, `The timing background of ${step} stops before the resource matrix`).toBeLessThanOrEqual(
      cellLeft + 0.1,
    );
  }
}

/**
 * Whether the lanes popover has rows, and the steps whose popover row does not sit beside the
 * card's row for that step: same top and height within 1px, or both zero-height when the card's
 * row is hidden.
 */
function laneRowAlignment(rows: LaneRow[]): { hasRows: boolean; misaligned: (string | undefined)[] } {
  const beside = ({ lane, card }: LaneRow) =>
    card !== null &&
    (card.height === 0
      ? lane.height === 0
      : Math.abs(card.top - lane.top) < 1 && Math.abs(card.height - lane.height) < 1);
  return { hasRows: rows.length > 0, misaligned: rows.filter((row) => !beside(row)).map((row) => row.step) };
}

// ---------------------------------------------------------------------------------------------

test('the sample has the scenarios and steps these checks rely on', ({ sample }) => {
  expect(
    setupStepOf(scenarioNamed(sample, SAMPLE.parallelArrange)),
    'the parallel-arrange scenario has a Setup step',
  ).toBeTruthy();
  const priority = scenarioNamed(sample, SAMPLE.priorityBooking);
  expect(priority.steps.find(isBranchStepWithLogs), 'Real branch has log evidence').toBeTruthy();
  expect(
    priority.steps.some((step) => step.isValueMerge),
    'Real compiler merges carry report metadata',
  ).toBe(true);
  expect(scenarioNamed(sample, SAMPLE.bulkImportLinq)).toBeTruthy();
  expect(scenarioNamed(sample, SAMPLE.waitlisted)).toBeTruthy();
});

// Timing on a shared axis.

test('branch rows indent status, title and chevron per level; headings sit at their parent level', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));
  await expectBranchIndentation(page);
});

test("every step has a timing strip that fills its title row's background", async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));

  await expect(page.locator('.step-gantt'), 'Every step has a timing strip on the same axis').toHaveCount(8);
  expectTimingFillsRowBackgrounds(await timingTracksAndBackgrounds(page));
});

test('bars are placed in scenario time, on one axis across nested branches', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));

  const tracks = await timingBarPositions(page);
  for (const track of tracks.filter((candidate) => candidate.width > 0)) {
    expectNear(track.left, tracks[0].left, { under: 1 }, 'Timing axes align across nested branches');
  }
  // Steps 1 and 2 both started at 100 ms: parallel setup bars share their actual start.
  expectNear(barOf(tracks[1]).start, 0.1, { under: 0.01 }, 'Parallel setup bars share their actual start');
  expectNear(barOf(tracks[2]).start, 0.1, { under: 0.01 }, 'Parallel setup bars share their actual start');
  // Step 7 ran from 500 to 1000 ms, even though it sits below shorter rows.
  expectNear(barOf(tracks[7]).start, 0.5, { under: 0.01 }, 'Join timing uses scenario time, not row-relative time');
  expectNear(barOf(tracks[7]).end, 1, { under: 0.01 }, 'Join timing uses scenario time, not row-relative time');
});

test('a step that was not taken has no execution bar', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));
  await expect(page.locator('[data-step="flow-5"] .gantt-bar'), 'Untaken steps have no execution bars').toHaveCount(0);
});

test('at phone width branches keep their indentation, the page does not scroll sideways, and timing stays readable', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));

  await page.setViewportSize(PHONE);

  await expectBranchIndentation(page);
  await expectNoHorizontalPageScroll(page);
  const axis = await boundingBoxOf(stepRow(page, 'flow-7').locator('.gantt-track'));
  expect(axis.width, 'Mobile keeps a readable timing strip').toBeGreaterThanOrEqual(56);
});

test('the real parallel-arrange scenario draws execution bars', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, scenarioNamed(sample, SAMPLE.parallelArrange));
  expect(await page.locator('.gantt-bar').count()).toBeGreaterThan(0);
});

// Nested branches.

test('a nested switch stays inside the taken if arm', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));
  await expect(
    page.locator('.flow-branch[data-condition="1"][data-arm="0"] .flow-branch'),
    'Nested switch stays inside the selected if arm',
  ).toHaveCount(2);
});

test('the untaken else arm is folded until its heading is clicked', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));
  await expect(stepRow(page, 'flow-6'), 'Untaken else is folded').toBeHidden();

  await branchToggle(page, 1, 1).click();

  await expect(stepRow(page, 'flow-6')).toBeVisible();
});

test('a condition step titles its branch "If …", once, and keeps its timing', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, readableBranches(sample));
  const condition = stepRow(page, 'flow-0');

  await expect(condition.locator('.dn'), 'The condition step itself supplies the If title').toHaveText(
    'If Alice is a priority case',
    { useInnerText: true },
  );
  await expect(
    page.locator('.flow-heading').filter({ hasText: 'If Alice is a priority case' }),
    'No duplicate If heading',
  ).toHaveCount(0);
  await expect(condition.locator('.step-gantt'), 'The If row retains timing').toHaveCount(1);
});

test('the If title is only shown; the model keeps the original step name', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, readableBranches(sample));
  const modelName = await page
    .locator('#model')
    // The embedded JSON is the report model the page was written from (trusted, as in report-file.ts).
    .evaluate((node: HTMLElement) => (JSON.parse(node.textContent) as ReportModel).scenarios[0].steps[0].displayName);
  expect(modelName, 'Original test names remain unchanged').toBe('Given Alice is a priority case');
});

test("clicking a condition's title opens nothing; its log glyph opens the evidence by keyboard", async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, readableBranches(sample));
  const condition = stepRow(page, 'flow-0');

  await condition.locator('.dn').click();
  await expect(condition.locator('.step-body'), 'Condition titles do not disclose evidence').toBeHidden();

  await condition.locator('.step-logs-toggle').focus();
  await page.keyboard.press('Enter');
  await stepAnimationSettled(condition);
  await expect(condition.locator('.step-body'), 'The log glyph opens condition evidence by keyboard').toBeVisible();
});

test('the condition chevron folds and unfolds its branch, leaving evidence open and rows in order', async ({
  openReport,
  sample,
  page,
}) => {
  const scenario = readableBranches(sample);
  await showScenario(openReport, sample, scenario);
  const condition = stepRow(page, 'flow-0');
  await condition.locator('.step-logs-toggle').focus();
  await page.keyboard.press('Enter');
  await stepAnimationSettled(condition);

  await condition.locator('.flow-condition-toggle').click();
  await expect(stepRow(page, 'flow-1'), 'The condition chevron folds its branch').toBeHidden();
  await expect(condition.locator('.step-body'), 'Branch folding leaves condition evidence open').toBeVisible();

  await condition.locator('.flow-condition-toggle').click();
  await expect(stepRow(page, 'flow-1'), 'The condition chevron reveals its children').toBeVisible();
  const order = await page
    .locator('.step-entry')
    .evaluateAll((rows: HTMLElement[]) => rows.map((row) => row.dataset.step));
  expect(order, 'Folding and evidence preserve registration order').toEqual(scenario.steps.map((step) => step.stepId));
});

test('branch headings read as plain outcomes, with the exact source label on hover', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, readableBranches(sample));

  expect(await ownText(branchToggle(page, 0, 1))).toBe('Otherwise');
  const matched = branchToggle(page, 3, 0);
  expect(await ownText(matched), 'Simple outcome labels omit C# case and the binding variable').toBe('Waitlisted');
  await expect(matched, 'Exact source label remains available').toHaveAttribute('title', /case Waitlisted waitlisted/);
  expect(await ownText(branchToggle(page, 3, 1)), 'Negated patterns must not be mistaken for a type and variable').toBe(
    'not null',
  );
});

test('a false condition stays visible with its true arm folded and Otherwise shown', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, falseCondition(sample));
  const condition = stepRow(page, 'flow-0');

  await expect(condition, 'A false condition remains visible with its own result').toBeVisible();
  await expect(condition.locator('.flow-condition-toggle')).toHaveAttribute('aria-expanded', 'false');
  await expect(stepRow(page, 'flow-1')).toBeHidden();
  await expect(stepRow(page, 'flow-2'), 'Otherwise remains independently visible').toBeVisible();
});

test('the untaken true arm of a false condition can still be opened', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, falseCondition(sample));

  await stepRow(page, 'flow-0').locator('.flow-condition-toggle').click();

  await expect(stepRow(page, 'flow-1'), 'Untaken true-arm evidence remains inspectable').toBeVisible();
});

test('a condition with a custom phase prefix is titled "If" too', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, nestedIf(sample));
  await expect(stepRow(page, 'flow-1').locator('.dn'), 'Custom phase prefixes also become If').toHaveText(
    'If the slot is ready',
    { useInnerText: true },
  );
});

test('folding and unfolding an outer condition keeps the inner branch as it was', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, nestedIf(sample));
  const chevronOf = (stepId: string) => stepRow(page, stepId).locator('.flow-condition-toggle');

  await chevronOf('flow-1').click();
  await expect(stepRow(page, 'flow-2')).toBeHidden();
  await chevronOf('flow-0').click();
  await expect(stepRow(page, 'flow-1')).toBeHidden();
  await chevronOf('flow-0').click();
  await expect(stepRow(page, 'flow-1')).toBeVisible();

  await expect(stepRow(page, 'flow-2'), 'Outer disclosure preserves the nested branch state').toBeHidden();
});

/** readableBranches with the if condition false: the true arm (step 1) untaken, Otherwise (2) run. */
function falseCondition(sample: ReportModel): ReportScenario {
  const scenario = readableBranches(sample);
  scenario.scenarioId = 'false-if';
  Object.assign(scenario.steps[1], notTaken('if'));
  Object.assign(scenario.steps[2], { status: 'passed', skipReason: null });
  return scenario;
}

// Prerequisites.

test("opening a step's timing names its prerequisites without opening its logs", async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));
  const book = stepRow(page, 'flow-7');

  await book.locator('.step-gantt').click();

  await expect(
    book.getByRole('button', { name: 'Given slot 01 is available', exact: true }),
    'Dependencies are named on demand',
  ).toBeVisible();
  await expect(book.locator('.step-body:visible'), 'Timing disclosure does not open logs').toHaveCount(0);
});

test('following a prerequisite into a folded branch unfolds it', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));
  const book = stepRow(page, 'flow-7');
  await book.locator('.step-gantt').click();
  // Fold the if arm that holds "When approving Jane".
  await stepRow(page, 'flow-1').locator('.flow-condition-toggle').click();

  await book.getByRole('button', { name: 'When approving Jane', exact: true }).click();

  await expect(stepRow(page, 'flow-4'), 'Dependency navigation reveals collapsed ancestors').toBeVisible();
  // Prerequisites are named, not drawn as dependency lines.
  await expect(page.locator('.step-dependency-pixels')).toHaveCount(0);
  await saveScreenshot(page, 'nested');
});

test('Escape in an open prerequisite list returns focus to the timing disclosure', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, scenarioNamed(sample, SAMPLE.parallelArrange));
  const first = page.locator('.step-entry:not(.step-lifecycle)').first();
  await first.locator('.step-gantt').click();

  const setupLink = first.getByRole('button', { name: 'Setup', exact: true });
  await setupLink.focus();
  await setupLink.press('Escape');

  await expect(first.locator('.step-gantt'), 'Escape returns focus to the timing disclosure').toBeFocused();
});

test('collapsed steps keep their status, duration, bar and lifecycle guides', async ({ openReport, sample, page }) => {
  const scenario = scenarioNamed(sample, SAMPLE.parallelArrange);
  await showScenario(openReport, sample, scenario);
  const first = stepWhere(scenario, 'first ordinary step', (step) => !step.isLifecycle);
  const teardown = stepWhere(scenario, 'Teardown', (step) => step.displayName === 'Teardown');
  for (const step of [first, setupStepIn(scenario), teardown]) {
    const row = stepRow(page, step.stepId);
    await expect(row).not.toContainClass('open');
    await expect(row.locator('.scenario-status')).toBeVisible();
    await expect(row.locator('.step-gantt .step-duration')).toHaveText(/\d/);
    await expect(row.locator('.gantt-bar')).toBeVisible();
  }
  await expect(
    page.locator(`[data-join-step="${first.stepId}"] [data-source-step="${setupStepIn(scenario).stepId}"]`).first(),
  ).toBeAttached();
  await expect(
    page.locator(`[data-join-step="${teardown.stepId}"] [data-source-step="${teardown.stepId}"]`).first(),
  ).toBeAttached();
});

test('renamed teardown still explains the last prerequisite', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));
  const row = stepRow(page, 'flow-2');
  await row.locator('.step-gantt').click();
  await expect(row.locator('.step-prerequisites')).toContainText('After all steps. Last to finish:');
  await expect(row.locator('.predecessor-link')).toHaveText('Then the patient is ready');
});

test('notes keep the evidence icon and duration centered on ordinary and lifecycle rows', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));
  for (const width of [1200, 560]) {
    await page.setViewportSize({ width, height: 1100 });
    for (const id of ['flow-0', 'flow-2']) {
      const row = stepRow(page, id);
      const offsets = await row.evaluate((node) => {
        const center = (el: Element) => {
          const box = el.getBoundingClientRect();
          return box.top + box.height / 2;
        };
        return ['.step-logs-toggle svg', '.step-duration'].map((selector) => {
          const item = node.querySelector(selector);
          if (!item) throw new Error(`missing ${selector}`);
          return center(item) - center(node);
        });
      });
      expect(Math.max(...offsets.map(Math.abs))).toBeLessThanOrEqual(2);
    }
  }
});

test('following a prerequisite to Setup reveals the lifecycle row and focuses its timing', async ({
  openReport,
  sample,
  page,
}) => {
  const scenario = scenarioNamed(sample, SAMPLE.parallelArrange);
  await showScenario(openReport, sample, scenario);
  const first = page.locator('.step-entry:not(.step-lifecycle)').first();
  await first.locator('.step-gantt').click();

  await first.getByRole('button', { name: 'Setup', exact: true }).click();

  const setupTiming = stepRow(page, setupStepIn(scenario).stepId).locator('.step-gantt');
  await expect(setupTiming, 'Navigating to setup reveals lifecycle metadata').toBeVisible();
  await expect(setupTiming, 'Lifecycle prerequisite receives keyboard focus').toBeFocused();
});

test('a collapsed lifecycle step still shows its evidence glyphs', async ({ openReport, sample, page }) => {
  const scenario = withSetupLogs(sample);
  await showScenario(openReport, sample, scenario);
  await expect(
    stepRow(page, setupStepIn(scenario).stepId).locator('.step-logs-toggle'),
    'Lifecycle evidence glyphs remain visible while the step is collapsed',
  ).toBeVisible();
});

test('following a prerequisite to a lifecycle step with logs opens its logs', async ({ openReport, sample, page }) => {
  const scenario = withSetupLogs(sample);
  await showScenario(openReport, sample, scenario);
  const first = page.locator('.step-entry:not(.step-lifecycle)').first();
  await first.locator('.step-gantt').click();

  await first.getByRole('button', { name: 'Setup', exact: true }).click();

  const setup = stepRow(page, setupStepIn(scenario).stepId);
  await expect(
    setup.locator('.step-logs-toggle'),
    'Lifecycle log disclosure matches its visible state',
  ).toHaveAttribute('aria-expanded', 'true');
  await stepAnimationSettled(setup);
  await expect(setup.locator('.step-body'), 'Navigating to lifecycle evidence opens its logs').toBeVisible();
});

/** The real parallel-arrange scenario, with a log on its Setup step. */
function withSetupLogs(sample: ReportModel): ReportScenario {
  const scenario = structuredClone(scenarioNamed(sample, SAMPLE.parallelArrange));
  Object.assign(setupStepIn(scenario), { logMessages: [{ text: 'World ready' }] });
  return scenario;
}

// Step evidence.

test('the timing background takes in multiline notes, at wide and narrow widths', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));
  const row = stepRow(page, 'flow-0');

  for (const width of [1200, 560]) {
    await page.setViewportSize({ width, height: 1100 });
    const covers = await row.evaluate((entry: HTMLElement) => {
      const track = entry.querySelector('.gantt-track')?.getBoundingClientRect();
      const notes = entry.querySelector('.step-notes')?.getBoundingClientRect();
      if (!track || !notes) throw new Error('The step row has no timing track or no notes');
      return track.top <= notes.top && track.bottom >= notes.bottom;
    });
    expect(covers, `Non-matrix timing backgrounds include multiline notes (at ${width}px)`).toBe(true);
  }
});

test('sync markers sit mid-row on their timing band, which a note makes taller than the heading', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));

  for (const width of [1200, 560]) {
    await page.setViewportSize({ width, height: 1100 });
    // The guide is redrawn by a resize observer once the new width has been laid out.
    await expect(page.locator('.gantt-join-marker[data-source-step="flow-0"]')).not.toHaveCount(0);
    await nextFrames(page);

    const offsets = await markerOffsetsFromRowMiddle(page);
    expect(
      offsets.map((marker) => marker.step),
      `both ends of both joins are drawn (at ${width}px)`,
    ).toEqual(['flow-0', 'flow-1', 'flow-1', 'flow-2']);
    for (const { step, offset } of offsets) {
      expectNear(offset, 0, { within: 1 }, `Sync marker is centred on its row at width ${width}: ${step ?? '?'}`);
    }
  }
});

test('opened logs sit below the timing background', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));
  const row = stepRow(page, 'flow-0');

  await row.locator('.step-logs-toggle').click();
  await stepAnimationSettled(row);

  const below = await row.evaluate((entry: HTMLElement) => {
    const track = entry.querySelector('.gantt-track')?.getBoundingClientRect();
    const body = entry.querySelector('.step-body')?.getBoundingClientRect();
    if (!track || !body) throw new Error('The step row has no timing track or no body');
    return track.bottom <= body.top;
  });
  expect(below, 'Expanded logs remain outside the summary timing background').toBe(true);
});

test('ordinary steps have no fold chevron, and evidence glyphs carry no counters or labels', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));
  const row = stepRow(page, 'flow-0');

  await expect(row.locator('.step-head > .stw svg'), 'Ordinary steps have no disclosure chevron').toHaveCount(0);
  const glyphText = (await row.locator('.step-evidence-toggle').allTextContents()).join('');
  expect(glyphText, 'Glyph controls contain no counters or labels').toBe('');
});

test('the paperclip opens attachments by keyboard, in place of the open logs', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));
  const row = stepRow(page, 'flow-0');
  await row.locator('.step-logs-toggle').click();
  await stepAnimationSettled(row);

  await row.locator('.step-attachments-toggle').focus();
  await page.keyboard.press('Space');
  await stepAnimationSettled(row);

  await expect(
    row.locator('[data-evidence-panel="attachments"]'),
    'Paperclip reveals attachments by keyboard',
  ).toBeVisible();
  await expect(row.locator('[data-evidence-panel="logs"]'), 'Selecting attachments hides the log panel').toBeHidden();
  await expect(row.locator('.step-logs-toggle')).toHaveAttribute('aria-expanded', 'false');
  await expect(row.locator('.step-attachments-toggle')).toHaveAttribute('aria-expanded', 'true');
  await row.locator('.att summary').click();
  await expect(row.locator('.att-body'), 'Captured files remain readable').toBeVisible();
});

test('clicking the active glyph closes its panel', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));
  const row = stepRow(page, 'flow-0');
  await row.locator('.step-attachments-toggle').click();
  await stepAnimationSettled(row);

  await row.locator('.step-attachments-toggle').click();
  await stepAnimationSettled(row);

  await expect(row.locator('.step-body'), 'Clicking the active glyph closes its panel').toBeHidden();
});

// Steps that took no time, at phone width.

const instantAndBlocked = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    steps: [
      { index: 0, name: 'Then instant completion', startMs: 1000, durationMs: 0 },
      { index: 1, name: 'Then blocked', status: 'skipped', skipReason: 'dependency failed: earlier' },
    ],
  });

test('a zero-duration step keeps a visible mark at the end of the axis', async ({ openReport, sample, page }) => {
  await page.setViewportSize(PHONE);
  await showScenario(openReport, sample, instantAndBlocked(sample));

  const mark = await page
    .locator('.gantt-track')
    .first()
    .evaluate((track: HTMLElement) => {
      const axis = track.getBoundingClientRect();
      const bar = track.querySelector('.gantt-bar')?.getBoundingClientRect();
      if (!bar) throw new Error('The timing track has no bar');
      return { overhang: bar.right - axis.right, width: bar.width };
    });
  expect(mark.width, 'Zero-duration marks remain visible').toBeGreaterThanOrEqual(2);
  expect(mark.overhang, 'Zero-duration marks stay inside the shared axis').toBeLessThanOrEqual(0.1);
});

test('a step blocked by a failed dependency draws no bar', async ({ openReport, sample, page }) => {
  await page.setViewportSize(PHONE);
  await showScenario(openReport, sample, instantAndBlocked(sample));
  await expect(page.locator('.gantt-bar'), 'Blocked steps do not look as though they executed').toHaveCount(1);
});

// Compiler plumbing.

test('a successful value merge adds no row of its own', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, mergedValue(sample));
  await expect(stepRow(page, 'flow-1'), 'Successful value merge plumbing is hidden').toBeHidden();
});

test('a prerequisite link skips a successful merge and leads to the step behind it', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, mergedValue(sample));
  const consumer = stepRow(page, 'flow-2');
  await consumer.locator('.step-gantt').click();

  const link = consumer.locator('.predecessor-link');
  await expect(link, 'Prerequisites bypass successful merge plumbing').toHaveText('When booking Alice', {
    useInnerText: true,
  });
  await link.click();

  await expect(stepRow(page, 'flow-0').locator('.step-gantt')).toBeFocused();
  await expect(stepRow(page, 'flow-1')).toBeHidden();
});

test('the array of an array group adds no row, and a step that reads it names the steps of the group', async ({
  openReport,
  sample,
  page,
}) => {
  const imported = scenarioNamed(sample, SAMPLE.bulkImport);
  const groupArray = defined(
    imported.steps.find((step) => step.isGroupArray),
    'the array node of a real array group bound to a local',
  );
  const arrayReader = defined(
    imported.steps.find((step) => step.dependsOn.includes(groupArray.index)),
    'a step that reads the array',
  );
  await showScenario(openReport, sample, imported);

  await expect(stepRow(page, groupArray.stepId), 'The array of an array group does not add a visible row').toBeHidden();
  const linkedFrom = await stepRow(page, arrayReader.stepId)
    .locator('.predecessor-link')
    .evaluateAll((links: HTMLElement[]) => links.map((link) => Number(link.dataset.from)));
  expect(linkedFrom, 'A step that reads the array names the steps of the group as its prerequisites').toEqual([
    ...arrayReader.dependsOn.filter((from) => from !== groupArray.index),
    ...groupArray.dependsOn,
  ]);
});

test('a failed value merge stays visible for diagnosis', async ({ openReport, sample, page }) => {
  const scenario = mergedValue(sample);
  scenario.scenarioId = 'failed-merge';
  Object.assign(scenario.steps[1], { status: 'failed', exception: 'No selected branch value' });
  await showScenario(openReport, sample, scenario);

  await expect(stepRow(page, 'flow-1'), 'Failed merge remains visible for diagnosis').toBeVisible();
});

test('pattern-binding plumbing stays hidden until a prerequisite link asks for it', async ({
  openReport,
  sample,
  page,
}) => {
  await showScenario(openReport, sample, readableBranches(sample));
  await expect(
    stepRow(page, 'flow-4'),
    'Successful pattern-binding plumbing does not repeat the branch heading',
  ).toBeHidden();

  await stepRow(page, 'flow-5').locator('.step-gantt').click();
  const bindingLink = stepRow(page, 'flow-5').locator('.predecessor-link');
  await expect(bindingLink).toHaveText('Waitlisted (matched value)', { useInnerText: true });
  await bindingLink.click();

  await expect(stepRow(page, 'flow-4'), 'Explicit prerequisite navigation can reveal binding evidence').toBeVisible();
});

test('a failed pattern binding stays visible for diagnosis', async ({ openReport, sample, page }) => {
  const scenario = readableBranches(sample);
  scenario.scenarioId = 'failed-binding';
  Object.assign(scenario.steps[4], { status: 'failed', exception: 'Pattern extraction failed' });
  await showScenario(openReport, sample, scenario);

  await expect(stepRow(page, 'flow-4'), 'Failed binding plumbing remains visible for diagnosis').toBeVisible();
});

// The real conditional scenario.

test('its condition has one readable If title that keeps its Read and resource link', async ({
  openReport,
  sample,
  page,
}) => {
  const priority = scenarioNamed(sample, SAMPLE.priorityBooking);
  await showScenario(openReport, sample, priority);
  const conditionStep = stepWhere(priority, 'if condition', (step) => step.arms?.includes('if') === true);
  const condition = stepRow(page, conditionStep.stepId);

  await expect(condition.locator('.dn'), 'The real condition has one readable If title').toHaveText(/^If Alice/, {
    useInnerText: true,
  });
  await expect(
    condition.locator('.matrix-event[data-matrix-effect="Read"]'),
    'The condition Read stays on the If row',
  ).toHaveCount(1);
  expect(
    await condition.locator('.dn .message-resource').count(),
    'The condition preserves its linked resource label',
  ).toBeGreaterThan(0);
  await expect(
    condition.locator('.dn'),
    'Condition titles do not wrap resource links in an interactive ancestor',
  ).not.toHaveAttribute('role');
});

test('its compiler value merges add no visible rows', async ({ openReport, sample, page }) => {
  const priority = scenarioNamed(sample, SAMPLE.priorityBooking);
  await showScenario(openReport, sample, priority);

  for (const merge of priority.steps.filter((step) => step.isValueMerge && step.status !== 'failed')) {
    await expect(stepRow(page, merge.stepId), 'Real conditional value merges do not add visible rows').toBeHidden();
  }
});

// The old harness ran these layout checks at phone width only; they hold at desktop width too.
for (const [label, viewport] of [
  ['desktop', DESKTOP],
  ['phone', PHONE],
] as const) {
  test(`branch rows keep their indentation (${label} width)`, async ({ openReport, sample, page }) => {
    await page.setViewportSize(viewport);
    await showScenario(openReport, sample, scenarioNamed(sample, SAMPLE.priorityBooking));
    await expectBranchIndentation(page);
  });

  test(`opened branch evidence lines up with its indented status mark (${label} width)`, async ({
    openReport,
    sample,
    page,
  }) => {
    await page.setViewportSize(viewport);
    const priority = scenarioNamed(sample, SAMPLE.priorityBooking);
    await showScenario(openReport, sample, priority);
    const branchWithLogs = stepWhere(priority, 'branch step with logs', isBranchStepWithLogs);
    const row = stepRow(page, branchWithLogs.stepId);

    await row.locator('.step-logs-toggle').click();

    const aligned = await row.evaluate((entry: HTMLElement) => {
      const body = entry.querySelector('.step-body')?.getBoundingClientRect();
      const status = entry.querySelector('.scenario-status')?.getBoundingClientRect();
      if (!body || !status) throw new Error('The step row has no body or no status mark');
      return Math.abs(body.left - status.left) < 1;
    });
    expect(aligned, 'Expanded branch evidence stays aligned with its indented status').toBe(true);
  });

  test(`timing backgrounds stop before the resource matrix (${label} width)`, async ({ openReport, sample, page }) => {
    await page.setViewportSize(viewport);
    await showScenario(openReport, sample, scenarioNamed(sample, SAMPLE.priorityBooking));

    expectTimingStopsBeforeMatrix(await timingTrackEndsBesideMatrix(page));
  });
}

// At phone width the matrix folds into a summary column whose header opens the resource lanes
// in a popover (wider screens show the lanes in the card, so there is no popover to open).
test('at phone width, the live Appointment lifeline crosses the Otherwise heading in the resource-lanes popover', async ({
  openReport,
  sample,
  page,
}) => {
  await page.setViewportSize(PHONE);
  const priority = scenarioNamed(sample, SAMPLE.priorityBooking);
  await showScenario(openReport, sample, priority);

  await page.locator('.matrix-summary-header').click();
  const dialog = page.getByRole('dialog', { name: `Resource lanes for ${priority.displayName}` });
  await dialog.waitFor({ state: 'visible' });
  // The popover's rows are laid out against the card's rows; wait until they line up.
  await expect
    .poll(async () => laneRowAlignment(await laneRowsBesideCardRows(page)), 'every lane row sits beside its card row')
    .toEqual({ hasRows: true, misaligned: [] });
  await nextFrames(page);

  const otherwise = page.locator('.flow-branch[data-arm="1"] > .flow-heading');
  expect(
    await lifelineCrossesHeading(dialog, otherwise, resourceIdOf(priority, 'Appointment')),
    'Resource lifelines cross structural headings only while their lifetime continues',
  ).toBe(true);
});

// ---------------------------------------------------------------------------------------------
// The remaining checks run in the dark theme, which is where faint guides and hatching are
// easiest to lose.

/** Opens `scenario` with ?theme=dark and lets its timing settle. */
async function showDark(
  page: Page,
  openReport: OpenReport,
  sample: ReportModel,
  scenario: ReportScenario,
): Promise<ScenarioCard> {
  await page.setViewportSize({ width: 1200, height: 1000 });
  await page.emulateMedia({ colorScheme: 'dark' });
  const card = await showScenario(openReport, sample, scenario, { query: '?theme=dark' });
  await nextFrames(page);
  return card;
}

test('a lifeline crosses a branch heading only while its resource lives, folded or not', async ({
  openReport,
  sample,
  page,
}) => {
  const priority = scenarioNamed(sample, SAMPLE.priorityBooking);
  await showDark(page, openReport, sample, priority);
  const drill = page.locator('.scenario-drill');
  const otherwise = page.locator('.flow-branch[data-arm="1"] > .flow-heading');
  const appointment = resourceIdOf(priority, 'Appointment');
  const message = 'Resource lifelines cross structural headings only while their lifetime continues';

  expect(await lifelineCrossesHeading(drill, otherwise, appointment), message).toBe(true);
  expect(await lifelineCrossesHeading(drill, otherwise, resourceIdOf(priority, 'Patient')), message).toBe(false);

  await otherwise.locator('button').click();
  await nextFrames(page);
  expect(await lifelineCrossesHeading(drill, otherwise, appointment), `${message} (branch folded)`).toBe(true);

  await otherwise.locator('button').click();
  await saveScreenshot(page, 'conditional-dark');
});

test('the real waitlist scenario shows one readable outcome heading and hides its case bindings', async ({
  openReport,
  sample,
  page,
}) => {
  const waitlisted = scenarioNamed(sample, SAMPLE.waitlisted);
  await showDark(page, openReport, sample, waitlisted);

  expect(
    await ownText(page.locator('.flow-toggle[aria-expanded="true"]')),
    'The real waitlist scenario has one readable outcome heading',
  ).toBe('Waitlisted');
  for (const binding of waitlisted.steps.filter((step) => step.isBranchBinding && step.status !== 'failed')) {
    await expect(
      stepRow(page, binding.stepId),
      'Real compiler case bindings do not duplicate business headings',
    ).toBeHidden();
  }
  await saveScreenshot(page, 'waitlisted-dark');
});

/**
 * The bulk import: three "Given user …" steps feed "When importing the users" (a collection
 * fan-in with a merge guide), which feeds the single assertion "Then the import …".
 */
function bulkImport(sample: ReportModel): BulkImport {
  const scenario = scenarioNamed(sample, SAMPLE.bulkImportLinq);
  const importer = stepWhere(scenario, 'import step', (step) => step.displayName === 'When importing the users');
  const assertion = stepWhere(scenario, 'import assertion', (step) => step.displayName.startsWith('Then the import'));
  const users = scenario.steps.filter((step) => step.displayName.startsWith('Given user '));
  return { scenario, importer, assertion, users, userIds: users.map((step) => step.stepId) };
}

const joinOf = (page: Page, step: ReportStep) => page.locator(`.gantt-join[data-join-step="${step.stepId}"]`);

/** The merge guide spans every source row through the importer's row, at the importer's start. */
async function expectJoinSpansSources(page: Page, join: Locator, sourceIds: string[]): Promise<void> {
  await nextFrames(page);
  const guide = await joinGuideGeometry(join, sourceIds);
  const detail = JSON.stringify(guide);
  expectNear(guide.x, guide.start, { under: 1 }, `The join guide sits at the importer's start time: ${detail}`);
  expect(guide.top, `The join guide reaches the first source row: ${detail}`).toBeLessThanOrEqual(guide.first + 0.5);
  expect(guide.bottom, `The join guide reaches through the importer: ${detail}`).toBeGreaterThanOrEqual(
    guide.last - 0.5,
  );
  expect(guide.x, 'The guide stays in the timing area').toBeLessThan(guide.right);
  expect(guide.dashed, 'The guide line is dashed').not.toBe('none');
  expect(guide.ticks, 'The guide marks the three sources plus the join').toBe(4);
}

/**
 * Marker kinds: 'finished' (a cross on the line) for a source done before the last one, 'last'
 * (an arrow into the line) for the last finisher, 'join' (an arrow out of the line) for the step
 * that waited. Only last-finisher and joining rows draw a solid line.
 */
async function expectJoinMarkers(join: Locator, expected: JoinMarker[]): Promise<void> {
  expect(
    await joinMarkers(join),
    'Join markers distinguish completed dependencies, the last finishers, and the joining step',
  ).toEqual(expected);
  expect(await joinSegments(join), 'Only the last-finisher and joining rows use solid vertical lines').toEqual(
    expected.map((marker) => ({ step: marker.step, solid: marker.kind !== 'finished' })),
  );
  for (const marker of await markerOffsetsFromLine(join)) {
    const message = `Crosses straddle the line; last-finisher arrows precede it and joining arrows follow it: ${JSON.stringify(marker)}`;
    if (marker.kind === 'finished') {
      expect(marker.left, message).toBeLessThan(0);
      expect(marker.right, message).toBeGreaterThan(0);
    } else if (marker.kind === 'last') {
      expect(marker.right, message).toBeLessThan(0);
    } else {
      expect(marker.left, message).toBeGreaterThan(0);
    }
  }
}

/** In the sample the third user step finishes last; the others finish before it. */
const sampleMarkers = ({ users, importer }: BulkImport): JoinMarker[] =>
  users
    .map((step, index): JoinMarker => ({ step: step.stepId, kind: index === 2 ? 'last' : 'finished' }))
    .concat({ step: importer.stepId, kind: 'join' });

test('a collection fan-in has one merge guide, and Setup dependencies get none', async ({
  openReport,
  sample,
  page,
}) => {
  const bulk = bulkImport(sample);
  await showDark(page, openReport, sample, bulk.scenario);

  await expect(joinOf(page, bulk.importer), 'A collection fan-in has one merge guide').toHaveCount(1);
  await expect(
    page.locator('.gantt-join'),
    'Three Setup releases, the importer, its assertion and Teardown have guides',
  ).toHaveCount(6);
  const sources = await joinSources(joinOf(page, bulk.importer));
  expect(sources, 'Merge guides use all data predecessors and exclude Setup').toEqual(bulk.userIds);
});

test('a single prerequisite gets a solid guide with an incoming and an outgoing arrow', async ({
  openReport,
  sample,
  page,
}) => {
  const bulk = bulkImport(sample);
  await showDark(page, openReport, sample, bulk.scenario);
  const single = joinOf(page, bulk.assertion);

  expect(await joinSources(single), 'The assertion connects to its sole data prerequisite').toEqual([
    bulk.importer.stepId,
  ]);
  expect(await joinMarkers(single), 'Single dependencies have an incoming and outgoing arrow').toEqual([
    { step: bulk.importer.stepId, kind: 'last' },
    { step: bulk.assertion.stepId, kind: 'join' },
  ]);
  await expect(
    single.locator('.gantt-join-segment:not(.is-solid)'),
    'Both single-dependency segments are solid',
  ).toHaveCount(0);
});

test('a merge guide spans its sources to the joining step and marks who finished last', async ({
  openReport,
  sample,
  page,
}) => {
  const bulk = bulkImport(sample);
  await showDark(page, openReport, sample, bulk.scenario);
  const join = joinOf(page, bulk.importer);

  await expectJoinSpansSources(page, join, bulk.userIds);
  await expectJoinMarkers(join, sampleMarkers(bulk));
});

test('pointing near a guide highlights all of it, and moving away clears it', async ({ openReport, sample, page }) => {
  const bulk = bulkImport(sample);
  await showDark(page, openReport, sample, bulk.scenario);
  const join = joinOf(page, bulk.importer);

  const segment = await boundingBoxOf(join.locator('.gantt-join-segment').first());
  await page.mouse.move(segment.x + 3, segment.y + 10);
  await expect(join, 'Hovering near a segment highlights the complete dependency guide').toContainClass('is-hovered');
  await page.mouse.move(20, 100);
  await expect(join, 'Leaving the guide clears its highlight').not.toContainClass('is-hovered');
  await saveScreenshot(page, 'bulk-join-dark');
});

test('at phone width the merge guide still spans its sources', async ({ openReport, sample, page }) => {
  const bulk = bulkImport(sample);
  await showDark(page, openReport, sample, bulk.scenario);

  await page.setViewportSize(PHONE);

  await expectJoinSpansSources(page, joinOf(page, bulk.importer), bulk.userIds);
});

test('sources that finish at the same moment are all marked as last finishers', async ({
  openReport,
  sample,
  page,
}) => {
  const bulk = bulkImport(sample);
  await showDark(page, openReport, sample, tiedFinish(bulk));
  const join = joinOf(page, bulk.importer);

  await expectJoinSpansSources(page, join, bulk.userIds);
  const second = bulk.users[1].stepId;
  await expectJoinMarkers(
    join,
    sampleMarkers(bulk).map((marker) => (marker.step === second ? { ...marker, kind: 'last' } : marker)),
  );
});

test('a merge guide leaves an unrelated row between its sources blank', async ({ openReport, sample, page }) => {
  const bulk = bulkImport(sample);
  const unrelated = buildStep(sample, {
    index: 100,
    name: 'Given an unrelated service is ready',
    startMs: 0,
    durationMs: 50,
    after: [bulk.scenario.steps[0].index],
  });
  const steps = bulk.scenario.steps;
  await showDark(page, openReport, sample, {
    ...bulk.scenario,
    steps: [...steps.slice(0, 2), unrelated, ...steps.slice(2)],
  });
  const join = joinOf(page, bulk.importer);

  await expectJoinSpansSources(page, join, bulk.userIds);
  expect(await joinCrossesRow(join, unrelated.stepId), 'Merge guides leave unrelated rows blank').toBe(false);
});

/** The bulk import with the second user step running on until the third one finishes. */
function tiedFinish({ scenario, users }: BulkImport): ReportScenario {
  const lastEnd = users[2].offsetMs + users[2].durationMs;
  return {
    ...scenario,
    steps: scenario.steps.map((step) =>
      step.stepId === users[1].stepId ? { ...step, durationMs: lastEnd - step.offsetMs } : step,
    ),
  };
}

test('a queued step carries a sync line at its release and another where its bar starts', async ({
  openReport,
  sample,
  page,
}) => {
  await showDark(page, openReport, sample, queuedJoin(sample));

  const sync = await queuedJoinGeometry(page, { queuedStep: 'flow-2', releaseFraction: QUEUED_RELEASE });
  const detail = JSON.stringify(sync);
  const prerequisiteSegments = sync.segments.filter((candidate) => candidate.step !== 'flow-2');
  expect(prerequisiteSegments, `Both prerequisite rows carry a segment: ${detail}`).toHaveLength(2);
  for (const segment of prerequisiteSegments) {
    expectNear(
      segment.x,
      sync.release,
      { under: 1 },
      `Prerequisite rows carry the sync line at the release moment: ${detail}`,
    );
  }
  const own = sync.segments.filter((segment) => segment.step === 'flow-2');
  expect(own, 'A queued step has a line at the release and another where its bar starts').toHaveLength(2);
  expect(
    own.some((segment) => Math.abs(segment.x - sync.release) < 1),
    'one line at the release',
  ).toBe(true);
  expect(
    own.some((segment) => Math.abs(segment.x - sync.start) < 1),
    'one line at the bar start',
  ).toBe(true);
  expect(
    own.every((segment) => segment.solid),
    "Both of the queued step's lines are solid",
  ).toBe(true);
  expect(sync.marker, 'The joining arrow points into the bar start, not the release').toBeGreaterThanOrEqual(
    sync.start - 0.5,
  );
});

test("hatching fills the queued step's wait, from release to start", async ({ openReport, sample, page }) => {
  await showDark(page, openReport, sample, queuedJoin(sample));

  const sync = await queuedJoinGeometry(page, { queuedStep: 'flow-2', releaseFraction: QUEUED_RELEASE });
  const detail = JSON.stringify(sync);
  const hatch = expectTruthy(sync.hatch, `The wait is hatched: ${detail}`);
  expectNear(hatch.left, sync.release, { under: 1 }, `Hatching spans the wait from release to start: ${detail}`);
  expectNear(hatch.right, sync.start, { under: 1 }, `Hatching spans the wait from release to start: ${detail}`);
  expect(hatch.top, 'The wait hatch fills the queued row').toBeLessThanOrEqual(sync.row.top + 0.5);
  expect(hatch.bottom, 'The wait hatch fills the queued row').toBeGreaterThanOrEqual(sync.row.bottom - 0.5);
  expect(sync.background, 'The wait hatch is a stripe pattern').toContain('repeating-linear-gradient');
  await page.mouse.move((hatch.left + hatch.right) / 2, (hatch.top + hatch.bottom) / 2);
  const tip = page.getByRole('tooltip').filter({ hasText: 'Waited 300.0 ms' });
  await expect(tip).toBeVisible();
  await expect(page.locator('[data-join-step="flow-2"]')).toContainClass('is-hovered');
  await page.mouse.move(0, 0);
  await expect(tip).toBeHidden();
  await saveScreenshot(page, 'queued-join-dark');
});

test('resting on the timing area fades step text; pointing at a title or leaving brings it back', async ({
  openReport,
  sample,
  page,
}) => {
  await showDark(page, openReport, sample, queuedJoin(sample));
  const { timing, title } = await fadePoints(page);

  // The fade waits a beat on purpose, so these checks wait fixed times rather than polling: each
  // delay is how long the pointer rests, and the opacity after it is what is checked.
  await page.mouse.move(timing.x, timing.y);
  expect(await titleOpacity(page), 'Sweeping across the timing area does not flash a fade').toBeGreaterThan(0.9);
  // eslint-disable-next-line playwright/no-wait-for-timeout -- the rest before the fade is what is measured.
  await page.waitForTimeout(1000);
  expect(await titleOpacity(page), 'Resting on the timing area fades step text').toBeLessThan(0.3);
  expect(await barOpacity(page), 'Timing bars stay visible while text fades').toBeGreaterThan(0.05);
  // The bars are read against the step's status node and its duration, so those stay. (With timing
  // shown the heading has no offset; the bar's position is the offset.)
  await expect(page.locator('[data-step="flow-0"] .step-head .step-offset')).toHaveCount(0);
  for (const part of STEADY_STEP_PARTS) {
    expect(
      await effectiveOpacity(page, `[data-step="flow-0"] .step-head ${part}`),
      `The step node and its timings do not fade with the text: ${part}`,
    ).toBeGreaterThan(0.9);
  }

  await page.mouse.move(title.x, title.y);
  // eslint-disable-next-line playwright/no-wait-for-timeout -- how soon the text returns is what is measured.
  await page.waitForTimeout(400);
  expect(await titleOpacity(page), 'Pointing at a step title brings the text back').toBeGreaterThan(0.9);

  await page.mouse.move(timing.x, timing.y);
  // eslint-disable-next-line playwright/no-wait-for-timeout -- the rest before the fade is what is measured.
  await page.waitForTimeout(1000);
  expect(await titleOpacity(page), 'Resting fades the text again').toBeLessThan(0.3);
  await page.mouse.move(5, 5);
  // eslint-disable-next-line playwright/no-wait-for-timeout -- how soon the text returns is what is measured.
  await page.waitForTimeout(400);
  expect(await titleOpacity(page), 'Leaving the steps brings the text back at once').toBeGreaterThan(0.9);
});

test('hiding timing hides bars, waits and sync lines, and leaves the card open', async ({
  openReport,
  sample,
  page,
}) => {
  const card = await showDark(page, openReport, sample, queuedJoin(sample));
  const toggle = page.locator('.card-tools .timing-toggle');
  await expect(toggle, 'Timing shows by default').toHaveAttribute('aria-pressed', 'true');

  await toggle.click();

  await expect(card.root, 'The timing toggle does not collapse its scenario').not.toContainClass('collapsed');
  await expect(toggle).toHaveAttribute('aria-pressed', 'false');
  await expect
    .poll(() => timingVisibility(page), 'Hiding timing hides bars, waits and sync lines')
    .toEqual(['hidden', 'hidden', 'hidden']);
});

test('hidden timing stays hidden after a reload, and Enter on the toggle brings it back', async ({
  openReport,
  sample,
  page,
}) => {
  const card = await showDark(page, openReport, sample, queuedJoin(sample));
  const toggle = page.locator('.card-tools .timing-toggle');
  await toggle.click();

  await page.reload();
  await card.open();
  await expect(toggle, 'The hidden-timing choice persists').toHaveAttribute('aria-pressed', 'false');
  await expect.poll(() => barVisibility(page)).toBe('hidden');

  await toggle.press('Enter');
  await expect(card.root, 'Keyboard activation does not collapse its scenario either').not.toContainClass('collapsed');
  await expect.poll(() => barVisibility(page), 'Timing comes back').toBe('visible');
});

interface Point {
  x: number;
  y: number;
}

/**
 * Where to point for the fade checks, on the queued step: a spot in its timing area clear of its
 * title text, and a spot on the title text itself.
 */
function fadePoints(page: Page): Promise<{ timing: Point; title: Point }> {
  return page.evaluate(() => {
    const trackElement = document.querySelector('[data-step="flow-2"] .gantt-track');
    const titleElement = document.querySelector('[data-step="flow-2"] .dn');
    if (!trackElement || !titleElement) throw new Error('The queued step has no timing track or no title');
    const track = trackElement.getBoundingClientRect();
    const text = document.createRange();
    text.selectNodeContents(titleElement);
    const words = text.getBoundingClientRect();
    return {
      timing: { x: Math.max(words.right + 40, track.left + track.width * 0.55), y: (track.top + track.bottom) / 2 },
      title: { x: words.left + 4, y: (words.top + words.bottom) / 2 },
    };
  });
}

/** A computed style property of the first element matching `selector`. */
const computedStyleOf = (page: Page, selector: string, property: string): Promise<string> =>
  page.evaluate(
    ({ target, name }) => {
      const element = document.querySelector(target);
      if (!element) throw new Error(`No ${target} in the report`);
      return getComputedStyle(element).getPropertyValue(name);
    },
    { target: selector, name: property },
  );
const opacityOf = async (page: Page, selector: string): Promise<number> =>
  Number(await computedStyleOf(page, selector, 'opacity'));
const titleOpacity = (page: Page) => opacityOf(page, '[data-step="flow-0"] .dn');
const barOpacity = (page: Page) => opacityOf(page, '[data-step="flow-0"] .gantt-bar');
/** Parts of a step heading that stay put while the step text fades. */
const STEADY_STEP_PARTS = ['.scenario-status', '.step-duration'];
/**
 * How opaque the first element matching `selector` looks: its opacity times every ancestor's,
 * since a faded parent fades its children however opaque they are themselves.
 */
const effectiveOpacity = (page: Page, selector: string): Promise<number> =>
  page.evaluate((target) => {
    const element = document.querySelector(target);
    if (!element) throw new Error(`No ${target} in the report`);
    let opacity = 1;
    for (let node: Element | null = element; node && node !== document.body; node = node.parentElement) {
      opacity *= Number(getComputedStyle(node).opacity);
    }
    return opacity;
  }, selector);
const barVisibility = (page: Page) => computedStyleOf(page, '.gantt-bar', 'visibility');
/** The visibility of the first bar, wait hatch and sync-line layer. */
const timingVisibility = (page: Page): Promise<string[]> =>
  Promise.all(
    ['.gantt-bar', '.gantt-wait', '.gantt-joins'].map((selector) => computedStyleOf(page, selector, 'visibility')),
  );

// ---------------------------------------------------------------------------------------------
// Measurements of the step flow: branch indentation, timing strips and join guides. Each runs in
// the page and returns plain numbers or flags; the tests decide what is right. Positions are
// viewport CSS pixels (getBoundingClientRect), like support/layout.ts.

/** Pixels each branch level indents its rows. */
const INDENT_PER_DEPTH = 12;

interface StepIndentation {
  depth: number;
  left: number;
  controlLeft: number;
  chevronLeft: number | null;
  gap: number;
}

/**
 * For every visible step title row: its branch depth, the left edge of its status mark, of its
 * first control and of its fold chevron (null when it has none), and the gap from the status mark
 * to the start of the title text.
 */
function stepIndentation(page: Page): Promise<StepIndentation[]> {
  return page.locator('.step-head').evaluateAll((heads: HTMLElement[]) =>
    heads.flatMap((head) => {
      const mark = head.querySelector('.scenario-status');
      const title = head.querySelector('.dn');
      const chevron = head.querySelector('.flow-condition-toggle');
      const entry = head.parentElement;
      const control = head.firstElementChild;
      if (!head.getBoundingClientRect().height) return [];
      if (!mark || !title || !entry || !control) throw new Error('A step head is missing its status, title or row');
      if (getComputedStyle(mark).visibility === 'hidden') return [];
      const markBox = mark.getBoundingClientRect();
      const titleTextLeft = title.getBoundingClientRect().left + parseFloat(getComputedStyle(title).paddingLeft);
      return [
        {
          depth: Number(entry.style.getPropertyValue('--step-flow-depth') || 0),
          left: markBox.left,
          controlLeft: control.getBoundingClientRect().left,
          chevronLeft: chevron?.getBoundingClientRect().left ?? null,
          gap: titleTextLeft - markBox.right,
        },
      ];
    }),
  );
}

/** For every branch heading with a visible toggle: its depth and the toggle's left edge. */
function branchHeadingIndentation(page: Page): Promise<{ depth: number; left: number }[]> {
  return page.locator('.flow-branch').evaluateAll((branches: HTMLElement[]) =>
    branches.flatMap((branch) => {
      const toggle = branch.querySelector(':scope > .flow-heading .flow-toggle');
      if (!toggle?.getBoundingClientRect().height) return [];
      return [
        { depth: Number(branch.style.getPropertyValue('--flow-depth')), left: toggle.getBoundingClientRect().left },
      ];
    }),
  );
}

interface Edges {
  left: number;
  right: number;
  top: number;
  bottom: number;
}

interface TrackBackground {
  step: string | undefined;
  track: Edges | null;
  background: Edges;
}

/**
 * For every visible step title row: its step id, the edges of its timing track (null when it has
 * none), and the edges of the background the track should cover.
 *
 * Outside the resource matrix the whole padded entry is the background. Its bottom is the entry's
 * (above the border) unless details follow the title: an open body, notes, or listed
 * prerequisites; then the background stops with the title row. Inside the matrix the background
 * is the title row itself.
 */
function timingTracksAndBackgrounds(page: Page): Promise<TrackBackground[]> {
  return page.locator('.step-head').evaluateAll((heads: HTMLElement[]) => {
    const edges = ({ left, right, top, bottom }: DOMRect) => ({ left, right, top, bottom });
    const measure = (head: HTMLElement) => {
      const row = head.getBoundingClientRect();
      const entry = head.parentElement;
      if (!entry) throw new Error('A step head has no row');
      const outer = entry.getBoundingClientRect();
      const track = entry.querySelector('.gantt-track')?.getBoundingClientRect();
      const padded = !entry.classList.contains('matrix-row');
      const details = entry.matches('.open,:has(.step-notes),:has(>.step-prerequisites:not([hidden]))');
      const bottom =
        padded && !details ? outer.bottom - parseFloat(getComputedStyle(entry).borderBottomWidth) : row.bottom;
      return {
        step: entry.dataset.step,
        track: track ? edges(track) : null,
        background: { left: row.left, right: row.right, top: padded ? outer.top : row.top, bottom },
      };
    };
    return heads.filter((head) => head.getBoundingClientRect().height > 0).map(measure);
  });
}

interface TrackBesideMatrix {
  step: string | undefined;
  trackRight: number;
  firstCellLeft: number | null;
}

/**
 * For every visible step title row: its step id, the right edge of its timing track, and the left
 * edge of its first visible resource-matrix cell (null when it has none).
 */
function timingTrackEndsBesideMatrix(page: Page): Promise<TrackBesideMatrix[]> {
  return page.locator('.step-head').evaluateAll((heads: HTMLElement[]) =>
    heads
      .filter((head) => head.getBoundingClientRect().height > 0)
      .map((head) => {
        const entry = head.parentElement;
        const track = entry?.querySelector('.gantt-track');
        if (!entry || !track) throw new Error('A step head has no row or no timing track');
        const firstCell = [...entry.querySelectorAll('.matrix-cell,.matrix-summary-cell')]
          .map((cell) => cell.getBoundingClientRect())
          .find((cell) => cell.width > 0);
        return {
          step: entry.dataset.step,
          trackRight: track.getBoundingClientRect().right,
          firstCellLeft: firstCell?.left ?? null,
        };
      }),
  );
}

interface TrackPosition {
  left: number;
  width: number;
  start: number | null;
  end: number | null;
}

/**
 * For every timing track, in row order: its left edge and width, and where its bar starts and ends
 * as a fraction of the track (0 = scenario start, 1 = scenario end; null without a bar).
 */
function timingBarPositions(page: Page): Promise<TrackPosition[]> {
  return page.locator('.gantt-track').evaluateAll((tracks: HTMLElement[]) =>
    tracks.map((track) => {
      const axis = track.getBoundingClientRect();
      const bar = track.querySelector('.gantt-bar')?.getBoundingClientRect();
      return {
        left: axis.left,
        width: axis.width,
        start: bar ? (bar.left - axis.left) / axis.width : null,
        end: bar ? (bar.right - axis.left) / axis.width : null,
      };
    }),
  );
}

/** Where the bar of a measured track starts and ends; throws when the track has no bar. */
function barOf(track: TrackPosition): { start: number; end: number } {
  if (track.start === null || track.end === null) throw new Error('The timing track has no bar');
  return { start: track.start, end: track.end };
}

/**
 * Whether the drawn lifeline of resource `resourceId` (in `root`) passes through `heading`: tested
 * at 10%, 50% and 90% of the heading's height, on the centre of the resource's column.
 */
async function lifelineCrossesHeading(root: Locator, heading: Locator, resourceId: string | null): Promise<boolean> {
  const bounds = await heading.boundingBox();
  if (!bounds) throw new Error('The heading is not rendered.');
  return root.evaluate(
    (node: HTMLElement, { bounds, resourceId }) => {
      const inColumn = (element: HTMLElement | SVGElement) => element.dataset.resourceColumn === resourceId;
      const lifeline = [...node.querySelectorAll<SVGPathElement>('.matrix-track-bridges path')].find(inColumn);
      const column = [...node.querySelectorAll<HTMLElement>('.matrix-cell')]
        .filter(inColumn)
        .map((cell) => cell.getBoundingClientRect())
        .find((cell) => cell.width > 0);
      if (!lifeline || !column) return false;
      const toSvg = lifeline.getScreenCTM()?.inverse();
      if (!toSvg) throw new Error('The lifeline is not rendered');
      const x = (column.left + column.right) / 2;
      return [0.1, 0.5, 0.9].every((fraction) =>
        lifeline.isPointInStroke(new DOMPoint(x, bounds.y + bounds.height * fraction).matrixTransform(toSvg)),
      );
    },
    { bounds, resourceId },
  );
}

interface RowPlace {
  top: number;
  height: number;
}

interface LaneRow {
  step: string | undefined;
  lane: RowPlace;
  card: RowPlace | null;
}

/**
 * For every row of the open resource-lanes popover: its step id, its top and height, and the top
 * and height of the card's own row for the same step (null when the card has no such row).
 */
function laneRowsBesideCardRows(page: Page): Promise<LaneRow[]> {
  return page.evaluate(() => {
    const dialog = document.querySelector('.matrix-lanes-popover');
    const card = dialog?.closest('.card');
    if (!dialog || !card) throw new Error('No resource-lanes popover is open in a card');
    const cardRows = [
      ...card.querySelectorAll<HTMLElement>('.scenario-drill:not(.matrix-lanes-popover .scenario-drill) .step-entry'),
    ];
    const place = (element: Element) => {
      const { top, height } = element.getBoundingClientRect();
      return { top, height };
    };
    return [...dialog.querySelectorAll<HTMLElement>('.matrix-row')].map((laneRow) => {
      const source = cardRows.find((row) => row.dataset.step === laneRow.dataset.step);
      return { step: laneRow.dataset.step, lane: place(laneRow), card: source ? place(source) : null };
    });
  });
}

/**
 * The bulk import's scenario, the step that waits for the users ("importer"), the assertion after
 * it, and the user steps (with their ids).
 */
interface BulkImport {
  scenario: ReportScenario;
  importer: ReportStep;
  assertion: ReportStep;
  users: ReportStep[];
  userIds: string[];
}

interface JoinGuide {
  x: number;
  start: number;
  top: number;
  bottom: number;
  first: number;
  last: number;
  right: number;
  dashed: string;
  ticks: number;
}

/**
 * The geometry of a join guide (the vertical line from a step's prerequisites to the step):
 *   x, top, bottom   the line's left edge and vertical extent
 *   start            where the joining step's bar starts
 *   first            top of the highest source row among `sourceIds`
 *   last, right      bottom and right edge of the joining step's timing track
 *   dashed           the line's stroke-dasharray
 *   ticks            how many markers the guide draws
 */
function joinGuideGeometry(join: Locator, sourceIds: string[]): Promise<JoinGuide> {
  return join.evaluate((node: HTMLElement, ids) => {
    const find = (root: ParentNode, selector: string): Element => {
      const element = root.querySelector(selector);
      if (!element) throw new Error(`No ${selector} in the report`);
      return element;
    };
    const trackOf = (id: string) =>
      find(document, `.step-entry[data-step="${id}"] .gantt-track`).getBoundingClientRect();
    const line = find(node, '.gantt-join-line');
    const bounds = line.getBoundingClientRect();
    const joining = find(document, `.step-entry[data-step="${node.dataset.joinStep ?? ''}"]`);
    const track = find(joining, '.gantt-track').getBoundingClientRect();
    const bar = find(joining, '.gantt-bar').getBoundingClientRect();
    return {
      x: bounds.left,
      start: bar.left,
      top: bounds.top,
      bottom: bounds.bottom,
      first: Math.min(...ids.map((id) => trackOf(id).top)),
      last: track.bottom,
      right: track.right,
      dashed: getComputedStyle(line).strokeDasharray,
      ticks: node.querySelectorAll('.gantt-join-marker').length,
    };
  }, sourceIds);
}

/** The step ids a join guide lists as its sources (data-join-sources); null when it lists none. */
async function joinSources(join: Locator): Promise<string[] | null> {
  const json = await join.getAttribute('data-join-sources');
  // The report writes this attribute as a JSON array of step ids.
  return json === null ? null : (JSON.parse(json) as string[]);
}

interface JoinMarker {
  step: string | undefined;
  kind: string | undefined;
}

/** The markers of a join guide, in order: the step each marks and its kind (finished, last, join). */
function joinMarkers(join: Locator): Promise<JoinMarker[]> {
  return join
    .locator('.gantt-join-marker')
    .evaluateAll((markers: (HTMLElement | SVGElement)[]) =>
      markers.map((marker) => ({ step: marker.dataset.sourceStep, kind: marker.dataset.kind })),
    );
}

/**
 * For every join marker on the page: the step it marks, and how far its vertical middle sits from
 * the middle of that step's timing band (positive = below).
 */
function markerOffsetsFromRowMiddle(page: Page): Promise<{ step: string | undefined; offset: number }[]> {
  return page.locator('.gantt-join-marker').evaluateAll((markers: (HTMLElement | SVGElement)[]) =>
    markers.map((marker) => {
      const step = marker.dataset.sourceStep;
      const track = document.querySelector(`.step-entry[data-step="${step ?? ''}"] .gantt-track`);
      if (!track) throw new Error(`No timing band for the step a marker marks: ${step ?? '(none)'}`);
      const own = marker.getBoundingClientRect();
      const band = track.getBoundingClientRect();
      return { step, offset: (own.top + own.bottom) / 2 - (band.top + band.bottom) / 2 };
    }),
  );
}

/** The vertical segments of a join guide, in order: the row each crosses and whether it is solid. */
function joinSegments(join: Locator): Promise<{ step: string | undefined; solid: boolean }[]> {
  return join.locator('.gantt-join-segment').evaluateAll((segments: (HTMLElement | SVGElement)[]) =>
    segments.map((segment) => ({
      step: segment.dataset.sourceStep,
      solid: getComputedStyle(segment).strokeDasharray === 'none',
    })),
  );
}

/** Each marker's kind and its left and right edges relative to the guide line (negative = before it). */
function markerOffsetsFromLine(join: Locator): Promise<{ kind: string | undefined; left: number; right: number }[]> {
  return join.evaluate((node: HTMLElement) => {
    const line = node.querySelector('.gantt-join-line');
    if (!line) throw new Error('The join guide has no line');
    const x = line.getBoundingClientRect().left;
    return [...node.querySelectorAll<SVGElement>('.gantt-join-marker')].map((marker) => {
      const box = marker.getBoundingClientRect();
      return { kind: marker.dataset.kind, left: box.left - x, right: box.right - x };
    });
  });
}

/** Whether any segment of the join guide is drawn across the timing track of step `stepId`. */
function joinCrossesRow(join: Locator, stepId: string): Promise<boolean> {
  return join.evaluate((node: HTMLElement, id) => {
    const line = node.querySelector<SVGGraphicsElement>('.gantt-join-line');
    const track = document.querySelector(`.step-entry[data-step="${id}"] .gantt-track`);
    const toSvg = line?.getScreenCTM()?.inverse();
    if (!line || !track || !toSvg) throw new Error('The join guide has no rendered line, or the row no track');
    const row = track.getBoundingClientRect();
    const x = line.getBoundingClientRect().left;
    const segments = [...line.querySelectorAll<SVGPathElement>('path')];
    for (let y = row.top + 1; y < row.bottom - 1; y += 0.5) {
      const point = new DOMPoint(x, y).matrixTransform(toSvg);
      if (segments.some((segment) => segment.isPointInStroke(point))) return true;
    }
    return false;
  }, stepId);
}

interface QueuedJoin {
  release: number;
  start: number;
  segments: { step: string | undefined; x: number; solid: boolean }[];
  marker: number;
  hatch: Edges | null;
  row: { top: number; bottom: number };
  background: string | null;
}

/**
 * The join of a step that queued after its prerequisites finished:
 *   release     x of `releaseFraction` along the queued step's track (when its last prerequisite ended)
 *   start       x where the queued step's bar starts
 *   segments    the join's vertical segments: row, x, solid
 *   marker      left edge of the joining arrow
 *   hatch       the wait hatching's box (null when there is none or it is hidden)
 *   row         top and bottom of the queued step's track
 *   background  the hatching's background-image
 */
function queuedJoinGeometry(
  page: Page,
  { queuedStep, releaseFraction }: { queuedStep: string; releaseFraction: number },
): Promise<QueuedJoin> {
  return page.evaluate(
    ({ id, fraction }) => {
      const rectOf = (root: ParentNode, selector: string): DOMRect => {
        const element = root.querySelector(selector);
        if (!element) throw new Error(`No ${selector} in the report`);
        return element.getBoundingClientRect();
      };
      const entry = document.querySelector(`.step-entry[data-step="${id}"]`);
      const join = document.querySelector(`.gantt-join[data-join-step="${id}"]`);
      if (!entry || !join) throw new Error(`Step ${id} has no row or no join guide`);
      const track = rectOf(entry, '.gantt-track');
      const wait = entry.querySelector<HTMLElement>('.gantt-wait');
      const segments = [...join.querySelectorAll<SVGElement>('.gantt-join-segment')].map((segment) => ({
        step: segment.dataset.sourceStep,
        x: segment.getBoundingClientRect().left,
        solid: getComputedStyle(segment).strokeDasharray === 'none',
      }));
      const hatch = wait && !wait.hidden ? wait.getBoundingClientRect() : null;
      return {
        release: track.left + track.width * fraction,
        start: rectOf(entry, '.gantt-bar').left,
        segments,
        marker: rectOf(join, '.gantt-join-marker[data-kind="join"]').left,
        hatch: hatch && { left: hatch.left, right: hatch.right, top: hatch.top, bottom: hatch.bottom },
        row: { top: track.top, bottom: track.bottom },
        background: wait && getComputedStyle(wait).backgroundImage,
      };
    },
    { id: queuedStep, fraction: releaseFraction },
  );
}
