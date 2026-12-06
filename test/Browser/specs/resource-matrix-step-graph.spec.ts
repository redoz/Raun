// The step graph beside the matrix: each step's timing strip, and the prerequisite links between
// steps. Links must follow the recorded prerequisites exactly: forks, joins, guarded branches,
// nesting, and long chains, without inventing links between siblings or through merges.
import type { Page } from '@playwright/test';
import { test, expect, type OpenReport } from '../support/fixtures.ts';
import type { ReportPage } from '../support/report-page.ts';
import type { ReportModel, ReportScenario } from '../support/report-model.ts';
import { SAMPLE, scenarioNamed } from '../support/sample-scenarios.ts';
import { buildScenario, reportWith } from '../support/scenario-builder.ts';

test.use({ viewport: { width: 1400, height: 1000 } });

// ---------------------------------------------------------------------------------------------
// Hand-made scenarios. The sample only forks and joins once; these nest and chain further.

/**
 * The nested-dependencies steps, and their prerequisites by step index:
 * A; B,C,D after A; E,F after D; J after B,C; K after E,F,J.
 */
const NESTED_STEPS = ['A', 'B', 'C', 'D', 'E', 'F', 'J', 'K'];
const NESTED_PREREQUISITES: number[][] = [[], [0], [0], [0], [3], [3], [1, 2], [4, 5, 6]];

/**
 * A scenario without resources whose eight steps nest forks inside joins (NESTED_PREREQUISITES).
 * Nesting shows that no real connection is dropped or merged.
 */
const nestedDependencyScenario = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    scenarioId: 'nested-dependencies',
    displayName: 'nested dependencies',
    steps: NESTED_STEPS.map((name, index) => ({ index, name, after: NESTED_PREREQUISITES[index] ?? [] })),
  });

/** Thirty steps in one chain, each after the one before: does the timing graph scale? */
const longChainScenario = (sample: ReportModel): ReportScenario =>
  buildScenario(sample, {
    scenarioId: 'long-chain',
    displayName: 'a 30-step chain',
    steps: Array.from({ length: 30 }, (_, index) => ({
      index,
      name: `Step ${index}`,
      after: index ? [index - 1] : [],
    })),
  });

// ---------------------------------------------------------------------------------------------
// Opening a scenario and reading its step graph.

/** Renders a report holding only `scenario`, opens its card, and returns the report page. */
async function openScenario(
  openReport: OpenReport,
  sample: ReportModel,
  scenario: ReportScenario,
  name: string,
): Promise<ReportPage> {
  const report = await openReport({ model: reportWith(sample, scenario), name });
  await report.card(scenario.displayName).open();
  return report;
}

/** Every prerequisite link on the page (or under `scope`) as [from, to] step indexes. */
const prerequisiteLinks = (page: Page, scope = ''): Promise<[number, number][]> =>
  page
    .locator(`${scope} .predecessor-link`)
    .evaluateAll((links: HTMLElement[]) =>
      links.map((link): [number, number] => [Number(link.dataset.from), Number(link.dataset.to)]),
    );

/** The left edge of every visible step status square. */
const statusSquareLefts = (page: Page): Promise<number[]> =>
  page
    .locator('.step-head > .scenario-status')
    .evaluateAll((nodes) =>
      nodes.filter((node) => node.getBoundingClientRect().height > 0).map((node) => node.getBoundingClientRect().left),
    );

/** The left edge and width of every step title. */
const titleSpans = (page: Page): Promise<{ left: number; width: number }[]> =>
  page
    .locator('.step-entry .dn')
    .evaluateAll((nodes) =>
      nodes.map((node) => ({ left: node.getBoundingClientRect().left, width: node.getBoundingClientRect().width })),
    );

test.describe('parallel arrange', () => {
  const openParallel = (openReport: OpenReport, sample: ReportModel) =>
    openScenario(openReport, sample, scenarioNamed(sample, SAMPLE.parallelArrange), 'step-timing');

  test('has a timing strip per ordinary step, and prerequisites that keep the fork and join', async ({
    openReport,
    sample,
    page,
  }) => {
    await openParallel(openReport, sample);

    await expect(page.locator('.step-entry:not(.step-lifecycle) .step-gantt')).toHaveCount(5);
    // Links from step 0 (the lifecycle setup) are left out: every step depends on it.
    const links = (await prerequisiteLinks(page, '.step-entry:not(.step-lifecycle)')).filter(([from]) => from !== 0);
    expect(links, 'named prerequisites keep the fork and join, with no sibling links').toEqual([
      [1, 2],
      [1, 3],
      [2, 4],
      [3, 4],
      [4, 5],
    ]);
  });

  test('keeps the status squares of all steps in one column', async ({ openReport, sample, page }) => {
    await openParallel(openReport, sample);

    const lefts = await statusSquareLefts(page);
    expect(lefts.length, 'several steps to compare').toBeGreaterThan(1);
    for (const left of lefts) expect(left).toBe(lefts[0]);
  });

  test('does not move step titles while tracing prerequisites', async ({ openReport, sample, page }) => {
    await openParallel(openReport, sample);
    const before = await titleSpans(page);

    await page.locator('.step-gantt').nth(2).hover();

    expect(await titleSpans(page)).toEqual(before);
    await page.screenshot({ path: test.info().outputPath('step-timing.png'), fullPage: true });
  });
});

for (const name of [SAMPLE.priorityBooking, SAMPLE.bookingOutcomes]) {
  test(`'${name}' groups its if/switch arms, folds untaken ones and keeps every real prerequisite`, async ({
    openReport,
    sample,
    page,
  }) => {
    const scenario = scenarioNamed(sample, name);
    await openScenario(
      openReport,
      sample,
      scenario,
      `step-branches-${scenario.scenarioId.replaceAll(/[^a-z0-9]/gi, '-')}`,
    );

    expect(
      await page.locator('.flow-branch').count(),
      'real if/switch arms have branch regions',
    ).toBeGreaterThanOrEqual(2);
    expect(
      await page.locator('.flow-toggle[aria-expanded="false"]').count(),
      'untaken branches are folded',
    ).toBeGreaterThan(0);
    // A value merge that did not fail only joins arms; links pass through it rather than to it.
    const transparent = new Set(
      scenario.steps.filter((step) => step.isValueMerge && step.status !== 'failed').map((step) => step.index),
    );
    const expected = scenario.steps.flatMap((step) =>
      step.dependsOn.filter((from) => !transparent.has(from)).map((from) => [from, step.index]),
    );
    const teardown = scenario.steps.find((step) => step.isLifecycle && step.displayName === 'Teardown');
    expect(teardown).toBeDefined();
    const ran = scenario.steps.filter(
      (step) => step !== teardown && !transparent.has(step.index) && step.status === 'passed',
    );
    const endTimes = ran.map((step) => step.offsetMs + step.durationMs);
    for (const step of ran.filter((step) => step.offsetMs + step.durationMs === Math.max(...endTimes))) {
      expected.push([step.index, scenario.steps[scenario.steps.length - 1].index]);
    }
    expect(
      await prerequisiteLinks(page),
      'guard, ordering and branch prerequisites stay, without synthetic merge links',
    ).toEqual(expected);
  });
}

test('nested forks and joins keep every actual prerequisite link', async ({ openReport, sample, page }) => {
  await openScenario(openReport, sample, nestedDependencyScenario(sample), 'step-dependencies-nested');

  expect(await prerequisiteLinks(page)).toEqual(
    NESTED_PREREQUISITES.flatMap((sources, to) => sources.map((from) => [from, to])),
  );
});

test('a 30-step chain gets one link per edge and a timing strip per step', async ({ openReport, sample, page }) => {
  await openScenario(openReport, sample, longChainScenario(sample), 'step-timing-wide');

  await expect(page.locator('.predecessor-link'), 'prerequisite controls scale with actual edges').toHaveCount(29);
  await expect(page.locator('.step-gantt'), 'every step keeps the same bounded time axis').toHaveCount(30);
});
