// The step flow inside a scenario card: every step on one shared timing axis, nested if/switch
// branches that fold, prerequisites named on demand, compiler plumbing (value merges, pattern
// bindings) kept out of sight unless it failed, join guides from prerequisites to the step that
// waited for them, and the switch that hides timing.
//
// Most checks use small hand-made scenarios (support/scenario-builder.js) so that the timing and
// branch shape is known exactly; the rest use real scenarios from the sample run.
const { test, expect, saveScreenshot } = require('../support/fixtures');
const { expectNear, expectNoHorizontalPageScroll } = require('../support/layout');
const { buildStep, buildScenario, reportWith, inArm, notTaken } = require('../support/scenario-builder');
const {
  INDENT_PER_DEPTH,
  stepIndentation,
  branchHeadingIndentation,
  rowsWhereTimingMissesTheBackground,
  rowsWhereTimingRunsIntoTheMatrix,
  timingBarPositions,
  lifelineCrossesHeading,
  lanesRowsMatchTheCard,
  joinGuideGeometry,
  joinMarkers,
  joinSegments,
  markerOffsetsFromLine,
  joinCrossesRow,
  queuedJoinGeometry,
} = require('../support/flow-geometry');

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
const nestedBookingFlow = (sample) =>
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
const readableBranches = (sample) =>
  buildScenario(sample, {
    scenarioId: 'readable-branches',
    steps: [
      {
        index: 0,
        name: 'Given Alice is a priority case',
        startMs: 0,
        durationMs: 100,
        arms: ['if', 'else'],
        logs: ['Evaluated the priority condition'],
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
const mergedValue = (sample) =>
  buildScenario(sample, {
    scenarioId: 'merged-value',
    steps: [
      { index: 0, name: 'When booking Alice', startMs: 0, durationMs: 100 },
      { index: 1, name: '«merge appointment»', startMs: 100, after: [0], isValueMerge: true },
      { index: 2, name: 'Then Alice has an appointment', startMs: 100, durationMs: 50, after: [1] },
    ],
  });

/** An if inside an if; the inner condition carries a custom phase prefix ('Eventually'). */
const nestedIf = (sample) =>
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
const stepWithEvidence = (sample) =>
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
        logs: ['Detailed evidence stays outside the timing background.'],
        attachments: [{ name: 'response.txt', value: 'A captured response' }],
      },
      { index: 1, name: 'Then the patient is ready', startMs: 100, durationMs: 50, after: [0] },
    ],
  });

/**
 * Step 2 waited: both prerequisites were done by 300 ms (the release, 30% along the axis), but it
 * only started at 600 ms.
 */
const QUEUED_RELEASE = 0.3;
const queuedJoin = (sample) =>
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
// Real scenarios from the sample run.

const PARALLEL_ARRANGE = 'customer books with parallel arrange';
const PRIORITY = 'priority patients get an urgent appointment';
const BULK_IMPORT = 'bulk user import via LINQ';
const WAITLISTED = 'a patient whose booking waits is put on the waitlist';

function realScenario(sample, name) {
  const scenario = sample.scenarios.find((candidate) => candidate.displayName === name);
  if (!scenario) throw new Error(`The sample has no scenario named "${name}".`);
  return scenario;
}

const setupStepOf = (scenario) => scenario.steps.find((step) => step.isLifecycle && step.displayName === 'Setup');
const resourceIdOf = (scenario, type) => scenario.resources.find((resource) => resource.type === type).id;

// ---------------------------------------------------------------------------------------------
// Helpers.

const stepRow = (page, stepId) => page.locator(`[data-step="${stepId}"]`);
const branchToggle = (page, condition, arm) =>
  page.locator(`.flow-branch[data-condition="${condition}"][data-arm="${arm}"] > .flow-heading button`);

/** Opens a report holding only `scenario`, expands its card and returns the card. */
async function showScenario(openReport, sample, scenario, { query = '' } = {}) {
  const report = await openReport({ model: reportWith(sample, scenario), query });
  const card = report.card(scenario.displayName);
  await card.open();
  return card;
}

/** Waits for a step row's evidence panel to finish opening or closing. */
const stepAnimationFinished = (row) =>
  row.evaluate(async (entry) => {
    await entry.stepAnimation?.finished;
  });

/** Waits two animation frames, so that resize observers have redrawn timing, joins and lanes. */
const afterTwoFrames = (page) =>
  page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))));

/** The text directly inside an element, without its child elements (a branch label without glyphs). */
const ownText = (locator) =>
  locator.evaluate((element) =>
    [...element.childNodes]
      .filter((node) => node.nodeType === Node.TEXT_NODE)
      .map((node) => node.textContent)
      .join('')
      .trim(),
  );

/**
 * Each branch level indents its rows by INDENT_PER_DEPTH: the status mark, the fold chevron, and
 * a branch heading (which sits at its parent's level, where its rows' controls start). The gap
 * between status mark and title stays the same at every depth.
 */
async function expectBranchIndentation(page) {
  const rows = await stepIndentation(page);
  const topLevel = rows.find((row) => row.depth === 0);
  expect(topLevel, 'a top-level step row is shown').toBeTruthy();
  const topLevelChevron = rows.find((row) => row.depth === 0 && row.chevronLeft !== null);

  for (const heading of await branchHeadingIndentation(page)) {
    const expected = topLevel.controlLeft + heading.depth * INDENT_PER_DEPTH;
    expectNear(heading.left, expected, { under: 1 }, 'Branch heading stays at its parent indentation level');
  }
  for (const row of rows) {
    const expectedLeft = topLevel.left + row.depth * INDENT_PER_DEPTH;
    expectNear(row.left, expectedLeft, { under: 1 }, 'Status squircle follows each branch indentation level');
    expectNear(row.gap, topLevel.gap, { under: 1 }, 'Status and title keep their normal spacing at every depth');
    if (row.chevronLeft === null) continue;
    expect(topLevelChevron, 'a top-level row has a chevron to compare with').toBeTruthy();
    const expectedChevron = topLevelChevron.chevronLeft + row.depth * INDENT_PER_DEPTH;
    expectNear(
      row.chevronLeft,
      expectedChevron,
      { under: 1 },
      'Step chevron follows the same indentation as its status',
    );
  }
}

// ---------------------------------------------------------------------------------------------

test('the sample has the scenarios and steps these checks rely on', ({ sample }) => {
  expect(
    setupStepOf(realScenario(sample, PARALLEL_ARRANGE)),
    'the parallel-arrange scenario has a Setup step',
  ).toBeTruthy();
  const priority = realScenario(sample, PRIORITY);
  const branchWithLogs = priority.steps.find(
    (step) => step.guards?.length && step.status === 'passed' && step.logs.length,
  );
  expect(branchWithLogs, 'Real branch has log evidence').toBeTruthy();
  expect(
    priority.steps.some((step) => step.isValueMerge),
    'Real compiler merges carry report metadata',
  ).toBe(true);
  expect(realScenario(sample, BULK_IMPORT)).toBeTruthy();
  expect(realScenario(sample, WAITLISTED)).toBeTruthy();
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
  expect(await rowsWhereTimingMissesTheBackground(page), 'Timing fills each title-row background').toEqual([]);
});

test('bars are placed in scenario time, on one axis across nested branches', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, nestedBookingFlow(sample));

  const tracks = await timingBarPositions(page);
  for (const track of tracks.filter((candidate) => candidate.width > 0)) {
    expectNear(track.left, tracks[0].left, { under: 1 }, 'Timing axes align across nested branches');
  }
  // Steps 1 and 2 both started at 100 ms: parallel setup bars share their actual start.
  expectNear(tracks[1].start, 0.1, { under: 0.01 }, 'Parallel setup bars share their actual start');
  expectNear(tracks[2].start, 0.1, { under: 0.01 }, 'Parallel setup bars share their actual start');
  // Step 7 ran from 500 to 1000 ms, even though it sits below shorter rows.
  expectNear(tracks[7].start, 0.5, { under: 0.01 }, 'Join timing uses scenario time, not row-relative time');
  expectNear(tracks[7].end, 1, { under: 0.01 }, 'Join timing uses scenario time, not row-relative time');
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
  const axis = await stepRow(page, 'flow-7').locator('.gantt-track').boundingBox();
  expect(axis.width, 'Mobile keeps a readable timing strip').toBeGreaterThanOrEqual(56);
});

test('the real parallel-arrange scenario draws execution bars', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, realScenario(sample, PARALLEL_ARRANGE));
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
    .evaluate((node) => JSON.parse(node.textContent).scenarios[0].steps[0].displayName);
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
  await stepAnimationFinished(condition);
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
  await stepAnimationFinished(condition);

  await condition.locator('.flow-condition-toggle').click();
  await expect(stepRow(page, 'flow-1'), 'The condition chevron folds its branch').toBeHidden();
  await expect(condition.locator('.step-body'), 'Branch folding leaves condition evidence open').toBeVisible();

  await condition.locator('.flow-condition-toggle').click();
  await expect(stepRow(page, 'flow-1'), 'The condition chevron reveals its children').toBeVisible();
  const order = await page.locator('.step-entry').evaluateAll((rows) => rows.map((row) => row.dataset.step));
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
  const chevronOf = (stepId) => stepRow(page, stepId).locator('.flow-condition-toggle');

  await chevronOf('flow-1').click();
  await expect(stepRow(page, 'flow-2')).toBeHidden();
  await chevronOf('flow-0').click();
  await expect(stepRow(page, 'flow-1')).toBeHidden();
  await chevronOf('flow-0').click();
  await expect(stepRow(page, 'flow-1')).toBeVisible();

  await expect(stepRow(page, 'flow-2'), 'Outer disclosure preserves the nested branch state').toBeHidden();
});

/** readableBranches with the if condition false: the true arm (step 1) untaken, Otherwise (2) run. */
function falseCondition(sample) {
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
  await showScenario(openReport, sample, realScenario(sample, PARALLEL_ARRANGE));
  const first = page.locator('.step-entry:not(.step-lifecycle)').first();
  await first.locator('.step-gantt').click();

  const setupLink = first.getByRole('button', { name: 'Setup', exact: true });
  await setupLink.focus();
  await setupLink.press('Escape');

  await expect(first.locator('.step-gantt'), 'Escape returns focus to the timing disclosure').toBeFocused();
});

test('following a prerequisite to Setup reveals the lifecycle row and focuses its timing', async ({
  openReport,
  sample,
  page,
}) => {
  const scenario = realScenario(sample, PARALLEL_ARRANGE);
  await showScenario(openReport, sample, scenario);
  const first = page.locator('.step-entry:not(.step-lifecycle)').first();
  await first.locator('.step-gantt').click();

  await first.getByRole('button', { name: 'Setup', exact: true }).click();

  const setupTiming = stepRow(page, setupStepOf(scenario).stepId).locator('.step-gantt');
  await expect(setupTiming, 'Navigating to setup reveals lifecycle metadata').toBeVisible();
  await expect(setupTiming, 'Lifecycle prerequisite receives keyboard focus').toBeFocused();
});

test('a collapsed lifecycle step still shows its evidence glyphs', async ({ openReport, sample, page }) => {
  const scenario = withSetupLogs(sample);
  await showScenario(openReport, sample, scenario);
  await expect(
    stepRow(page, setupStepOf(scenario).stepId).locator('.step-logs-toggle'),
    'Lifecycle evidence glyphs remain visible while the step is collapsed',
  ).toBeVisible();
});

test('following a prerequisite to a lifecycle step with logs opens its logs', async ({ openReport, sample, page }) => {
  const scenario = withSetupLogs(sample);
  await showScenario(openReport, sample, scenario);
  const first = page.locator('.step-entry:not(.step-lifecycle)').first();
  await first.locator('.step-gantt').click();

  await first.getByRole('button', { name: 'Setup', exact: true }).click();

  const setup = stepRow(page, setupStepOf(scenario).stepId);
  await expect(
    setup.locator('.step-logs-toggle'),
    'Lifecycle log disclosure matches its visible state',
  ).toHaveAttribute('aria-expanded', 'true');
  await stepAnimationFinished(setup);
  await expect(setup.locator('.step-body'), 'Navigating to lifecycle evidence opens its logs').toBeVisible();
});

/** The real parallel-arrange scenario, with a log on its Setup step. */
function withSetupLogs(sample) {
  const scenario = structuredClone(realScenario(sample, PARALLEL_ARRANGE));
  Object.assign(setupStepOf(scenario), { logs: ['World ready'], logMessages: [] });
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
    const covers = await row.evaluate((entry) => {
      const track = entry.querySelector('.gantt-track').getBoundingClientRect();
      const notes = entry.querySelector('.step-notes').getBoundingClientRect();
      return track.top <= notes.top && track.bottom >= notes.bottom;
    });
    expect(covers, `Non-matrix timing backgrounds include multiline notes (at ${width}px)`).toBe(true);
  }
});

test('opened logs sit below the timing background', async ({ openReport, sample, page }) => {
  await showScenario(openReport, sample, stepWithEvidence(sample));
  const row = stepRow(page, 'flow-0');

  await row.locator('.step-logs-toggle').click();
  await stepAnimationFinished(row);

  const below = await row.evaluate(
    (entry) =>
      entry.querySelector('.gantt-track').getBoundingClientRect().bottom <=
      entry.querySelector('.step-body').getBoundingClientRect().top,
  );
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
  await stepAnimationFinished(row);

  await row.locator('.step-attachments-toggle').focus();
  await page.keyboard.press('Space');
  await stepAnimationFinished(row);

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
  await stepAnimationFinished(row);

  await row.locator('.step-attachments-toggle').click();
  await stepAnimationFinished(row);

  await expect(row.locator('.step-body'), 'Clicking the active glyph closes its panel').toBeHidden();
});

// Steps that took no time, at phone width.

const instantAndBlocked = (sample) =>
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
    .evaluate((track) => {
      const axis = track.getBoundingClientRect();
      const bar = track.querySelector('.gantt-bar').getBoundingClientRect();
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
  const priority = realScenario(sample, PRIORITY);
  await showScenario(openReport, sample, priority);
  const condition = stepRow(page, priority.steps.find((step) => step.arms?.includes('if')).stepId);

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
  const priority = realScenario(sample, PRIORITY);
  await showScenario(openReport, sample, priority);

  for (const merge of priority.steps.filter((step) => step.isValueMerge && step.status !== 'failed')) {
    await expect(stepRow(page, merge.stepId), 'Real conditional value merges do not add visible rows').toBeHidden();
  }
});

// The old harness ran these layout checks at phone width only; they hold at desktop width too.
for (const [label, viewport] of [
  ['desktop', DESKTOP],
  ['phone', PHONE],
]) {
  test(`branch rows keep their indentation (${label} width)`, async ({ openReport, sample, page }) => {
    await page.setViewportSize(viewport);
    await showScenario(openReport, sample, realScenario(sample, PRIORITY));
    await expectBranchIndentation(page);
  });

  test(`opened branch evidence lines up with its indented status mark (${label} width)`, async ({
    openReport,
    sample,
    page,
  }) => {
    await page.setViewportSize(viewport);
    const priority = realScenario(sample, PRIORITY);
    await showScenario(openReport, sample, priority);
    const branchWithLogs = priority.steps.find(
      (step) => step.guards?.length && step.status === 'passed' && step.logs.length,
    );
    const row = stepRow(page, branchWithLogs.stepId);

    await row.locator('.step-logs-toggle').click();

    const aligned = await row.evaluate(
      (entry) =>
        Math.abs(
          entry.querySelector('.step-body').getBoundingClientRect().left -
            entry.querySelector('.scenario-status').getBoundingClientRect().left,
        ) < 1,
    );
    expect(aligned, 'Expanded branch evidence stays aligned with its indented status').toBe(true);
  });

  test(`timing backgrounds stop before the resource matrix (${label} width)`, async ({ openReport, sample, page }) => {
    await page.setViewportSize(viewport);
    await showScenario(openReport, sample, realScenario(sample, PRIORITY));

    expect(await rowsWhereTimingRunsIntoTheMatrix(page), 'Timing backgrounds stop before the resource matrix').toEqual(
      [],
    );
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
  const priority = realScenario(sample, PRIORITY);
  await showScenario(openReport, sample, priority);

  await page.locator('.matrix-summary-header').click();
  const dialog = page.getByRole('dialog', { name: `Resource lanes for ${priority.displayName}` });
  await dialog.waitFor({ state: 'visible' });
  // The popover's rows are laid out against the card's rows; wait until they line up.
  await expect.poll(() => lanesRowsMatchTheCard(page)).toBe(true);
  await afterTwoFrames(page);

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
async function showDark(page, openReport, sample, scenario) {
  await page.setViewportSize({ width: 1200, height: 1000 });
  await page.emulateMedia({ colorScheme: 'dark' });
  const card = await showScenario(openReport, sample, scenario, { query: '?theme=dark' });
  await afterTwoFrames(page);
  return card;
}

test('a lifeline crosses a branch heading only while its resource lives, folded or not', async ({
  openReport,
  sample,
  page,
}) => {
  const priority = realScenario(sample, PRIORITY);
  await showDark(page, openReport, sample, priority);
  const drill = page.locator('.scenario-drill');
  const otherwise = page.locator('.flow-branch[data-arm="1"] > .flow-heading');
  const appointment = resourceIdOf(priority, 'Appointment');
  const message = 'Resource lifelines cross structural headings only while their lifetime continues';

  expect(await lifelineCrossesHeading(drill, otherwise, appointment), message).toBe(true);
  expect(await lifelineCrossesHeading(drill, otherwise, resourceIdOf(priority, 'Patient')), message).toBe(false);

  await otherwise.locator('button').click();
  await afterTwoFrames(page);
  expect(await lifelineCrossesHeading(drill, otherwise, appointment), `${message} (branch folded)`).toBe(true);

  await otherwise.locator('button').click();
  await saveScreenshot(page, 'conditional-dark');
});

test('the real waitlist scenario shows one readable outcome heading and hides its case bindings', async ({
  openReport,
  sample,
  page,
}) => {
  const waitlisted = realScenario(sample, WAITLISTED);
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
function bulkImport(sample) {
  const scenario = realScenario(sample, BULK_IMPORT);
  const importer = scenario.steps.find((step) => step.displayName === 'When importing the users');
  const assertion = scenario.steps.find((step) => step.displayName.startsWith('Then the import'));
  const users = scenario.steps.filter((step) => step.displayName.startsWith('Given user '));
  return { scenario, importer, assertion, users, userIds: users.map((step) => step.stepId) };
}

const joinOf = (page, step) => page.locator(`.gantt-join[data-join-step="${step.stepId}"]`);

/** The merge guide spans every source row through the importer's row, at the importer's start. */
async function expectJoinSpansSources(page, join, sourceIds) {
  await afterTwoFrames(page);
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
async function expectJoinMarkers(join, expected) {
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
const sampleMarkers = ({ users, importer }) =>
  users
    .map((step, index) => ({ step: step.stepId, kind: index === 2 ? 'last' : 'finished' }))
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
    'Both multiple and single dependencies have guides; Setup dependencies do not',
  ).toHaveCount(2);
  const sources = JSON.parse(await joinOf(page, bulk.importer).getAttribute('data-join-sources'));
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

  expect(
    JSON.parse(await single.getAttribute('data-join-sources')),
    'The assertion connects to its sole data prerequisite',
  ).toEqual([bulk.importer.stepId]);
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

  const segment = await join.locator('.gantt-join-segment').first().boundingBox();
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
function tiedFinish({ scenario, users }) {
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
  for (const segment of sync.segments.filter((candidate) => candidate.step !== 'flow-2')) {
    expectNear(
      segment.x,
      sync.release,
      { under: 1 },
      `Prerequisite rows carry the sync line at the release moment: ${detail}`,
    );
  }
  const own = sync.segments.filter((segment) => segment.step === 'flow-2');
  expect(own.length, 'A queued step has a line at the release and another where its bar starts').toBe(2);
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
  expect(sync.hatch, `The wait is hatched: ${detail}`).toBeTruthy();
  expectNear(sync.hatch.left, sync.release, { under: 1 }, `Hatching spans the wait from release to start: ${detail}`);
  expectNear(sync.hatch.right, sync.start, { under: 1 }, `Hatching spans the wait from release to start: ${detail}`);
  expect(sync.hatch.top, 'The wait hatch fills the queued row').toBeLessThanOrEqual(sync.row.top + 0.5);
  expect(sync.hatch.bottom, 'The wait hatch fills the queued row').toBeGreaterThanOrEqual(sync.row.bottom - 0.5);
  expect(sync.background, 'The wait hatch is a stripe pattern').toContain('repeating-linear-gradient');
  await saveScreenshot(page, 'queued-join-dark');
});

test('resting on the timing area fades step text; pointing at a title or leaving brings it back', async ({
  openReport,
  sample,
  page,
}) => {
  await showDark(page, openReport, sample, queuedJoin(sample));
  const { timing, title } = await fadePoints(page);

  // The fade waits a beat on purpose, so these checks wait fixed times rather than polling.
  await page.mouse.move(timing.x, timing.y);
  expect(await titleOpacity(page), 'Sweeping across the timing area does not flash a fade').toBeGreaterThan(0.9);
  await page.waitForTimeout(1000);
  expect(await titleOpacity(page), 'Resting on the timing area fades step text').toBeLessThan(0.3);
  expect(await barOpacity(page), 'Timing bars stay visible while text fades').toBeGreaterThan(0.05);

  await page.mouse.move(title.x, title.y);
  await page.waitForTimeout(400);
  expect(await titleOpacity(page), 'Pointing at a step title brings the text back').toBeGreaterThan(0.9);

  await page.mouse.move(timing.x, timing.y);
  await page.waitForTimeout(1000);
  expect(await titleOpacity(page), 'Resting fades the text again').toBeLessThan(0.3);
  await page.mouse.move(5, 5);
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
  const timingVisibility = () =>
    page.evaluate(() =>
      ['.gantt-bar', '.gantt-wait', '.gantt-joins'].map(
        (selector) => getComputedStyle(document.querySelector(selector)).visibility,
      ),
    );
  await expect
    .poll(timingVisibility, 'Hiding timing hides bars, waits and sync lines')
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

/**
 * Where to point for the fade checks, on the queued step: a spot in its timing area clear of its
 * title text, and a spot on the title text itself.
 */
function fadePoints(page) {
  return page.evaluate(() => {
    const track = document.querySelector('[data-step="flow-2"] .gantt-track').getBoundingClientRect();
    const text = document.createRange();
    text.selectNodeContents(document.querySelector('[data-step="flow-2"] .dn'));
    const words = text.getBoundingClientRect();
    return {
      timing: { x: Math.max(words.right + 40, track.left + track.width * 0.55), y: (track.top + track.bottom) / 2 },
      title: { x: words.left + 4, y: (words.top + words.bottom) / 2 },
    };
  });
}

const opacityOf = (page, selector) =>
  page.evaluate((target) => Number(getComputedStyle(document.querySelector(target)).opacity), selector);
const titleOpacity = (page) => opacityOf(page, '[data-step="flow-0"] .dn');
const barOpacity = (page) => opacityOf(page, '[data-step="flow-0"] .gantt-bar');
const barVisibility = (page) => page.evaluate(() => getComputedStyle(document.querySelector('.gantt-bar')).visibility);
