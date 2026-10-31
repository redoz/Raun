// Failures, and scenarios with more lanes than fit. Thirteen lanes (the crowded fixture) fold into
// one activity column; the activity column opens the full lanes in a popover laid over the card.
// The viewer can also fold or unfold the lanes with a card tool, and that choice is remembered.
import type { Locator, Page } from '@playwright/test';
import { test, expect, type OpenReport } from '../support/fixtures.ts';
import type { StepRowElement } from '../support/report-dom.ts';
import type { ReportModel, ReportScenario } from '../support/report-model.ts';
import { expectNear } from '../support/layout.ts';
import { nextFrames } from '../support/report-page.ts';
import { SAMPLE, scenarioNamed } from '../support/sample-scenarios.ts';
import { MATRIX_VIEWPORT, WIDE_VIEWPORT, defined } from '../support/resource-matrix.ts';
import { laneColors } from '../support/resource-matrix-measure.ts';

test.use({ viewport: MATRIX_VIEWPORT });

test('a failed step still opens its evidence by itself beside the matrix', async ({ openReport, sample, page }) => {
  await openReport({ model: failureFixture(sample), name: 'resource-matrix-failure' });

  await expect(page.locator('.step-entry.status-failed.open .exc')).toBeVisible();
  await page.locator('.card').screenshot({ path: test.info().outputPath('resource-matrix-failure.png') });
});

/** The crowded fixture, opened; with its scenario model and the locators the checks use. */
interface CrowdedReport {
  scenario: ReportScenario;
  /** The lanes popover. */
  lanes: Locator;
  /** The popover's sideways lane scroller. */
  scroller: Locator;
}

async function openCrowded(openReport: OpenReport, sample: ReportModel, page: Page): Promise<CrowdedReport> {
  const model = crowdedFixture(sample);
  await openReport({ model, name: 'resource-matrix-crowded' });
  const scenario = defined(model.scenarios[0], 'the crowded scenario');
  const lanes = page.getByRole('dialog', { name: `Resource lanes for ${scenario.displayName}` });
  return { scenario, lanes, scroller: lanes.locator('.matrix-scroll') };
}

/** Clicks the first activity cell that shows a count, which opens the lanes popover. */
async function openLanes(page: Page, lanes: Locator): Promise<void> {
  await page.locator('.matrix-summary').filter({ hasText: /[0-9]/ }).first().click();
  await expect(lanes, 'activity opens a resource lane popover').toBeVisible();
}

/** The popover lies exactly over the card (within 2px), row for row, with no scroll of its own. */
async function expectLanesOverCard(lanes: Locator): Promise<void> {
  const geometry = await lanesOverlayAlignment(lanes);
  const detail = JSON.stringify(geometry);
  expectNear(geometry.top, 0, { under: 2 }, `the overlay sits on the scenario: ${detail}`);
  expectNear(geometry.height, 0, { under: 2 }, `the overlay matches the scenario's height: ${detail}`);
  expect(geometry.rows.length, 'the popover has step rows').toBeGreaterThan(0);
  for (const row of geometry.rows) {
    expectNear(row.top, 0, { under: 2 }, `overlay lanes stay aligned with the step rows: ${detail}`);
    expectNear(row.height, 0, { under: 2 }, `overlay lanes stay aligned with the step rows: ${detail}`);
  }
  expect(geometry.verticalOverflow, 'the overlay has no separate vertical scroll').toBeLessThan(2);
}

/** Waits until the popover has followed the card again (its `edge` within 2px of the card's). */
const lanesFollowCard = (page: Page, edge: 'top' | 'height'): Promise<void> =>
  expect.poll(async () => (await lanesDistanceFromCard(page))[edge]).toBeLessThan(2);

const reportScroller = (page: Page): Locator => page.locator('.report-view:has(>.tests-narrative)');

test('crowded lanes fold into one activity column', async ({ openReport, sample, page }) => {
  await openCrowded(openReport, sample, page);
  await expect(page.locator('.matrix-compact')).toHaveCount(1);
});

test('the lanes popover stays laid over the card while the report scrolls and steps open', async ({
  openReport,
  sample,
  page,
}) => {
  const { lanes } = await openCrowded(openReport, sample, page);
  const firstStepToggle = page.locator('.card .scenario-scroll .step-logs-toggle').first();
  await openLanes(page, lanes);
  await expectLanesOverCard(lanes);

  await test.step('scrolling the report moves the popover with the card, never over the app bar', async () => {
    await reportScroller(page).evaluate((node) => {
      node.scrollTop += 180;
    });
    await lanesFollowCard(page, 'top');
    await expectLanesOverCard(lanes);
    expect(await appBarHitBesideLanes(lanes), 'the scrolling overlay cannot cover the toolbar').toBe(true);
  });

  await test.step("opening and closing a step's logs resizes the popover with the card", async () => {
    await firstStepToggle.focus();
    await page.keyboard.press('Enter');
    await lanesFollowCard(page, 'height');
    await expectLanesOverCard(lanes);
    await firstStepToggle.focus();
    await page.keyboard.press('Enter');
    await lanesFollowCard(page, 'height');
  });

  await test.step('scrolling back brings it back to the top of the card', async () => {
    await reportScroller(page).evaluate((node) => {
      node.scrollTop = 0;
    });
    await lanesFollowCard(page, 'top');
  });
});

test('opening the lanes does not change the main report layout', async ({ openReport, sample, page }) => {
  const { lanes } = await openCrowded(openReport, sample, page);
  const sizeBefore = await cardSize(page.locator('.card'));

  await openLanes(page, lanes);

  expect(await cardSize(page.locator('.card'))).toEqual(sizeBefore);
});

test('the popover keeps every lane, and a lane in it can be selected and cleared', async ({
  openReport,
  sample,
  page,
}) => {
  const { scenario, lanes } = await openCrowded(openReport, sample, page);
  await openLanes(page, lanes);
  const lane = lanes.locator('.matrix-resource').first();

  await expect(lanes.locator('.matrix-resource'), 'every resource identity is there').toHaveCount(
    scenario.resources.length,
  );
  await lane.click();
  await expect(lane).toHaveAttribute('aria-pressed', 'true');
  await lane.click();
  await expect(lane, 'clicking the same lane clears its selection').toHaveAttribute('aria-pressed', 'false');
});

test('the popover gives every lane its own colour and scrolls sideways', async ({ openReport, sample, page }) => {
  const { scenario, lanes, scroller } = await openCrowded(openReport, sample, page);
  await openLanes(page, lanes);

  const colors = await laneColors(lanes.locator('.matrix-resource'));
  expect(new Set(colors).size, 'resource colours do not wrap around the palette').toBe(scenario.resources.length);
  expect(await scroller.evaluate((node) => node.scrollWidth > node.clientWidth)).toBe(true);
});

test.describe('the arrow buttons of the popover', () => {
  async function openLanesWithSelection(openReport: OpenReport, sample: ReportModel, page: Page) {
    const { lanes, scroller } = await openCrowded(openReport, sample, page);
    await openLanes(page, lanes);
    const lane = lanes.locator('.matrix-resource').first();
    await lane.click();
    return {
      lane,
      scroller,
      columnWidth: await lane.evaluate((node) => node.getBoundingClientRect().width),
      right: lanes.getByRole('button', { name: 'Scroll resource lanes right' }),
      left: lanes.getByRole('button', { name: 'Scroll resource lanes left' }),
    };
  }

  test('scroll one whole column per press, animated, keeping the selection', async ({ openReport, sample, page }) => {
    const { lane, scroller, columnWidth, right, left } = await openLanesWithSelection(openReport, sample, page);
    await recordScrollPositions(scroller);

    await right.click();
    await expect(lane, 'scrolling keeps the selected resource').toHaveAttribute('aria-pressed', 'true');
    expect(await settledScrollLeft(scroller), 'right advances exactly one whole column').toBe(columnWidth);
    const passed = await recordedScrollPositions(scroller);
    expect(
      passed.some((offset) => offset > 0 && offset < columnWidth),
      'the scroll animates through positions in between',
    ).toBe(true);

    await left.click();
    expect(await settledScrollLeft(scroller), 'left returns exactly one whole column').toBe(0);
  });

  test('move a whole column at once when reduced motion is preferred', async ({ openReport, sample, page }) => {
    const { scroller, columnWidth, right } = await openLanesWithSelection(openReport, sample, page);
    await page.emulateMedia({ reducedMotion: 'reduce' });

    await right.click();

    expect(await scroller.evaluate((node) => node.scrollLeft)).toBe(columnWidth);
  });

  test('count every press, however fast', async ({ openReport, sample, page }) => {
    const { scroller, columnWidth, right, left } = await openLanesWithSelection(openReport, sample, page);

    await clickTwiceAtOnce(right);
    expect(await settledScrollLeft(scroller), 'two rapid presses move two columns').toBe(columnWidth * 2);
    await clickTwiceAtOnce(left);
    expect(await settledScrollLeft(scroller), 'two rapid left presses come back as far').toBe(0);
  });
});

test('Escape dismisses the popover and gives focus back to the activity column', async ({
  openReport,
  sample,
  page,
}) => {
  const { lanes } = await openCrowded(openReport, sample, page);
  await openLanes(page, lanes);

  await lanes.locator('.matrix-event').first().focus();
  await page.keyboard.press('Escape');

  await expect(page.locator('.matrix-lanes-popover:popover-open')).toHaveCount(0);
  expect(
    await page.locator('.matrix-summary').evaluateAll((nodes) => nodes.some((node) => node === document.activeElement)),
    'dismissal restores keyboard focus',
  ).toBe(true);
});

test('a click outside dismisses the popover without stealing focus', async ({ openReport, sample, page }) => {
  await openCrowded(openReport, sample, page);
  await page.locator('.matrix-summary-header').focus();
  await page.keyboard.press('Enter');
  await expect(page.locator('.matrix-lanes-popover:popover-open')).toHaveCount(1);

  await page.locator('.tests-class-name').click();

  await expect(page.locator('.matrix-lanes-popover')).toHaveCount(0);
  await expect(page.locator('.tests-class-name')).toBeFocused();
});

test.describe('the lanes toggle', () => {
  const toggle = (page: Page): Locator => page.locator('.card-tools .matrix-toggle');
  const inlineLanes = (page: Page): Locator => page.locator('.card .matrix-resource:visible');
  /** Lets the report use all of a wide window. */
  const unlimitedWidth = (page: Page): Promise<void> =>
    page.locator('.tests-narrative').evaluate((node: HTMLElement) => {
      node.style.maxWidth = 'none';
    });

  /** Expanded lanes are all inline and, when they do not fit, scroll the card sideways. */
  async function expectExpandedLanesScroll(page: Page, scenario: ReportScenario): Promise<void> {
    const size = await page.locator('.card .scenario-scroll').evaluate((node) => ({
      scroll: node.scrollWidth,
      client: node.clientWidth,
    }));
    expect(size.scroll, `expanded lanes that do not fit scroll sideways: ${JSON.stringify(size)}`).toBeGreaterThan(
      size.client,
    );
    await expect(inlineLanes(page), 'every lane is inline while expanded').toHaveCount(scenario.resources.length);
  }

  test('with room, lanes are inline; folding them is remembered, and an unfold holds when room shrinks', async ({
    openReport,
    sample,
    page,
  }) => {
    const { scenario } = await openCrowded(openReport, sample, page);
    await page.setViewportSize(WIDE_VIEWPORT);
    await unlimitedWidth(page);

    await expect(page.locator('.matrix-compact')).toHaveCount(0);
    await expect(inlineLanes(page), 'lanes return inline when there is room').toHaveCount(scenario.resources.length);
    // The viewer can fold lanes that fit (room for the steps) and unfold lanes that do not (scrolling).
    await expect(toggle(page)).toHaveAttribute('aria-label', 'Collapse resources');
    await toggle(page).click();
    await expect(page.locator('.matrix-compact')).toHaveCount(1);
    await expect(page.locator('.card'), 'folding the lanes keeps the scenario open').not.toHaveClass(/\bcollapsed\b/);
    await expect(toggle(page)).toHaveAttribute('aria-label', 'Expand resources');

    await page.reload();
    await unlimitedWidth(page);
    await expect(
      page.locator('.matrix-compact'),
      'folded lanes stay folded after a reload, even with room',
    ).toHaveCount(1);

    await toggle(page).click();
    await expect(page.locator('.matrix-compact')).toHaveCount(0);
    await page.setViewportSize(MATRIX_VIEWPORT);
    await nextFrames(page);
    await expect(page.locator('.matrix-compact'), 'an explicit unfold holds when the room shrinks').toHaveCount(0);
    await expectExpandedLanesScroll(page, scenario);
  });

  test('without a stored choice, lanes that do not fit fold by themselves and can be unfolded', async ({
    openReport,
    sample,
    page,
  }) => {
    const { scenario } = await openCrowded(openReport, sample, page);

    await expect(page.locator('.matrix-compact')).toHaveCount(1);
    await expect(toggle(page)).toHaveAttribute('aria-label', 'Expand resources');
    await toggle(page).click();
    await expect(page.locator('.matrix-compact')).toHaveCount(0);
    await expectExpandedLanesScroll(page, scenario);
  });
});

// ---------------------------------------------------------------------------------------------
// Measurements used only by this file. Each runs in the page and returns plain numbers or strings.

/** The card's width and height. */
const cardSize = (card: Locator): Promise<{ width: number; height: number }> =>
  card.evaluate((element) => {
    const { width, height } = element.getBoundingClientRect();
    return { width, height };
  });

interface LanesOverlayAlignment {
  /** Popover top minus card top. */
  top: number;
  /** Popover height minus card height. */
  height: number;
  /** Each popover step row against the card's own row at the same index. */
  rows: { top: number; height: number }[];
  verticalOverflow: number;
}

/**
 * How the lanes popover lies over its scenario card, once every step animation has finished: its
 * top and height against the card's, each of its step rows against the card's own row at the same
 * index, and how far its lane scroller overflows vertically.
 */
function lanesOverlayAlignment(lanes: Locator): Promise<LanesOverlayAlignment> {
  return lanes.evaluate(async (popup) => {
    const card = popup.closest('.card');
    const sheet = card?.querySelector('.scenario-sheet');
    const scroller = popup.querySelector('.matrix-scroll');
    if (!card || !sheet || !scroller) throw new Error('the lanes popover is not over a card with a step sheet');
    const rows = Array.from(card.querySelectorAll<StepRowElement>('.scenario-scroll .step-entry'));
    await Promise.all(rows.map((row) => row.stepAnimation?.finished ?? Promise.resolve()));
    await new Promise(requestAnimationFrame);
    const cardBox = card.getBoundingClientRect();
    const popupBox = popup.getBoundingClientRect();
    const original = Array.from(sheet.querySelectorAll('.step-entry'));
    return {
      top: popupBox.top - cardBox.top,
      height: popupBox.height - cardBox.height,
      rows: Array.from(popup.querySelectorAll('.step-entry')).map((row, index) => {
        const overlay = row.getBoundingClientRect();
        const sourceRow = original.at(index);
        if (!sourceRow) throw new Error(`the card has no step row ${index} under the popover's`);
        const source = sourceRow.getBoundingClientRect();
        return { top: overlay.top - source.top, height: overlay.height - source.height };
      }),
      verticalOverflow: scroller.scrollHeight - scroller.clientHeight,
    };
  });
}

/** How far the lanes popover's top and height are from its card's, as absolute distances. */
function lanesDistanceFromCard(page: Page): Promise<{ top: number; height: number }> {
  return page.evaluate(() => {
    const popup = document.querySelector('.matrix-lanes-popover');
    const card = popup?.closest('.card');
    if (!popup || !card) throw new Error('no lanes popover over a card');
    const popupBox = popup.getBoundingClientRect();
    const cardBox = card.getBoundingClientRect();
    return { top: Math.abs(popupBox.top - cardBox.top), height: Math.abs(popupBox.height - cardBox.height) };
  });
}

/** Whether a click 10px inside the popover's right edge, at the app bar's middle height, hits the app bar. */
function appBarHitBesideLanes(lanes: Locator): Promise<boolean> {
  return lanes.evaluate((popup) => {
    const bar = document.querySelector('.appbar');
    if (!bar) throw new Error('the report has no app bar');
    const barBox = bar.getBoundingClientRect();
    return bar.contains(
      document.elementFromPoint(popup.getBoundingClientRect().right - 10, barBox.top + barBox.height / 2),
    );
  });
}

/** A scroller that records the scrollLeft positions it passes through. */
interface RecordingScroller extends HTMLElement {
  scrollPositions?: number[];
}

/** Starts recording every scrollLeft the scroller passes through. */
function recordScrollPositions(scroller: Locator): Promise<void> {
  return scroller.evaluate((node: RecordingScroller) => {
    const positions: number[] = [];
    node.scrollPositions = positions;
    node.addEventListener('scroll', () => positions.push(node.scrollLeft));
  });
}

/** The scroll positions recorded since recordScrollPositions. */
const recordedScrollPositions = (scroller: Locator): Promise<number[]> =>
  scroller.evaluate((node: RecordingScroller) => node.scrollPositions ?? []);

/** The scroller's scrollLeft once it has stayed put for four animation frames. */
function settledScrollLeft(scroller: Locator): Promise<number> {
  return scroller.evaluate(async (node) => {
    let previous = node.scrollLeft;
    let stableFrames = 0;
    while (stableFrames < 4) {
      await new Promise(requestAnimationFrame);
      stableFrames = node.scrollLeft === previous ? stableFrames + 1 : 0;
      previous = node.scrollLeft;
    }
    return node.scrollLeft;
  });
}

/** Clicks the button twice within one task, as fast as a person never could. */
const clickTwiceAtOnce = (button: Locator): Promise<void> =>
  button.evaluate((element: HTMLElement) => {
    element.click();
    element.click();
  });

// ---------------------------------------------------------------------------------------------
// Fixtures used only by this file. Each changes the test's own copy of the sample model in place
// and returns it (with anything else its comment names).

/**
 * The reschedule scenario on its own, failed in its first Then step. The sample passes everywhere,
 * so this is how the matrix is seen next to failure evidence (which opens by itself).
 */
function failureFixture(model: ReportModel): ReportModel {
  const scenario = scenarioNamed(model, SAMPLE.reschedule);
  model.scenarios = [scenario];
  scenario.scenarioId = 'matrix-failure-fixture';
  scenario.displayName += ' (failure fixture)';
  scenario.status = 'failed';
  const failedStep = defined(
    scenario.steps.find((step) => !step.isLifecycle && step.phase === 'Then'),
    'a Then step in the reschedule scenario',
  );
  failedStep.status = 'failed';
  failedStep.exception = 'Matrix failure fixture: expected the appointment to use the later slot.';
  model.summary = { ...model.summary, passed: 0, failed: 1, skipped: 0 };
  return model;
}

/**
 * The failure fixture plus eight more resources of the first resource's type, all created by the
 * first ordinary step, and an 80-line exception. Thirteen lanes do not fit beside the steps at
 * 1600px, so the card shows its one activity column and the lanes popover instead; the long
 * exception makes the card tall enough to scroll the report under the popover.
 */
function crowdedFixture(model: ReportModel): ReportModel {
  failureFixture(model);
  const scenario = defined(model.scenarios[0], 'the failure fixture scenario');
  const seed = defined(scenario.resources[0], 'a resource to copy');
  const arrange = defined(
    scenario.steps.find((step) => !step.isLifecycle),
    'an ordinary step',
  );
  for (let index = 0; index < 8; index++) {
    const resource = { ...seed, id: `matrix-fixture-${index}`, key: `fixture-${index}`, events: [] };
    scenario.resources.push(resource);
    arrange.effects.push({
      effect: 'Create',
      type: seed.type,
      key: resource.key,
      resourceId: resource.id,
      offsetMs: 0,
      data: null,
    });
  }
  scenario.displayName = 'Many resources (matrix fixture)';
  defined(
    scenario.steps.find((step) => step.status === 'failed'),
    'the failed step',
  ).exception = Array.from({ length: 80 }, (_, line) => `Exception detail ${line}`).join('\n');
  return model;
}
