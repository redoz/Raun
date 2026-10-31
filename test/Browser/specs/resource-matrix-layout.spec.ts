// The resource matrix in the default view: which cards get one, what it keeps of every step, and
// how its columns, rows, notes, timings and lane lines line up.
import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures.ts';
import type { CardElement } from '../support/report-dom.ts';
import type { ReportScenario } from '../support/report-model.ts';
import { expectNear, box, boxes } from '../support/layout.ts';
import { SAMPLE } from '../support/sample-scenarios.ts';
import {
  MATRIX_VIEWPORT,
  effectsOf,
  buildEveryScenario,
  openEveryScenario,
  expectNotesAlignedWithTitles,
  defined,
} from '../support/resource-matrix.ts';
import { laneColors } from '../support/resource-matrix-measure.ts';

test.use({ viewport: MATRIX_VIEWPORT });

/** Every timing keeps at least 12px of space before the right border that encloses it. */
async function expectTimingsInsetFromTheRight(page: Page): Promise<void> {
  const insets = await timingInsets(page);
  expect(insets.length, 'some timings are visible').toBeGreaterThan(0);
  expect(
    Math.min(...insets),
    `timings have 12px before their right border: ${JSON.stringify(insets)}`,
  ).toBeGreaterThanOrEqual(12);
}

test('collapsed scenario timings keep 12px from the right border', async ({ openReport, page }) => {
  await openReport();
  await expectTimingsInsetFromTheRight(page);
});

test('with every scenario open, card and step timings keep 12px from the right border', async ({
  openReport,
  page,
}) => {
  await openReport();
  await openEveryScenario(page);
  await expectTimingsInsetFromTheRight(page);
});

test('every recorded resource event is in the matrix, which replaces the resource events table', async ({
  openReport,
  sample,
  page,
}) => {
  await openReport();
  // Collapsed scenarios build their steps on first open: open and close each before counting.
  await buildEveryScenario(page);

  await expect(page.locator('.resource-events'), 'the matrix replaces duplicate Resource events tables').toHaveCount(0);
  await expect(page.locator('.matrix-event'), 'every recorded resource event remains inspectable').toHaveCount(
    sample.scenarios.flatMap(effectsOf).length,
  );
});

test('every scenario with resources shows its matrix by default, with no comparison controls', async ({
  openReport,
  sample,
  page,
}) => {
  await openReport();
  await buildEveryScenario(page);

  await expect(page.locator('.resource-matrix')).toHaveCount(sample.scenarios.filter(hasResources).length);
  await expect(
    page.locator('.flow-mode,.flow-dependencies,.actdiag'),
    'no comparison controls or the dependency prototype',
  ).toHaveCount(0);
});

test('lane headings share the scenario heading row, and hide with the collapsed scenario', async ({
  openReport,
  page,
}) => {
  const card = (await openReport()).card(SAMPLE.travelReminder);
  await buildEveryScenario(page);
  const firstHeading = card.root.locator('.matrix-resource').first();
  await expect(firstHeading, 'resource headings hide with the collapsed scenario').toBeHidden();

  await card.open();
  const head = await box(card.head);
  const headings = await boxes(card.root.locator('.matrix-resource'));
  expect(headings.length, 'the travel reminder has lane headings').toBeGreaterThan(0);
  for (const heading of headings) {
    expect(heading.top, 'resource headings share the scenario heading row').toBeLessThan(head.bottom);
    expect(heading.bottom, 'resource headings share the scenario heading row').toBeGreaterThan(head.top);
  }
  await expect(card.root.locator('.matrix-steps'), 'no separate Steps header row').toHaveCount(0);

  await card.head.click();
  await expect(firstHeading, 'resource headings hide again on collapse').toBeHidden();
});

test('an open card ends at its last row and leaves room around its chevron and duration', async ({
  openReport,
  page,
}) => {
  const card = (await openReport()).card(SAMPLE.travelReminder);
  await buildEveryScenario(page);
  await card.open();

  const cardBox = await box(card.root);
  const lastRow = defined((await boxes(card.root.locator('.matrix-row'))).at(-1), 'a matrix row');
  const chevron = await box(card.head.locator('.tw'));
  const duration = await box(card.head.locator('.dur'));
  const firstLane = await box(card.root.locator('.matrix-resource').first());
  // Within 1px: the border ends at the last grid row, without an empty footer.
  expect(Math.abs(cardBox.bottom - lastRow.bottom), 'the border ends at the last grid row').toBeLessThanOrEqual(1);
  expect(chevron.left - cardBox.left, 'the chevron has space inside the left border').toBeGreaterThanOrEqual(8);
  expect(firstLane.left - duration.right, 'the duration has space before the matrix').toBeGreaterThanOrEqual(12);
});

test('every scenario keeps all its steps, in registration order', async ({ openReport, sample }) => {
  const report = await openReport();

  for (const scenario of sample.scenarios) {
    const card = report.card(scenario.displayName);
    await card.open();
    const rows = card.root.locator('.step-entry');
    await expect(rows, 'every step, guard, merge and lifecycle row remains').toHaveCount(scenario.steps.length);
    await expect(card.root.locator('.scenario-drill'), 'one default step list per scenario').toHaveCount(1);
    const stepIds = await rows.evaluateAll((entries: HTMLElement[]) => entries.map((entry) => entry.dataset.step));
    expect(stepIds, 'registration order is preserved').toEqual(scenario.steps.map((step) => step.stepId));
  }
});

test('scenarios without resources keep their normal list, with no matrix', async ({ openReport, sample }) => {
  const report = await openReport();
  const withoutResources = sample.scenarios.filter((scenario) => !hasResources(scenario));
  expect(withoutResources.length, 'the sample has scenarios without resources').toBeGreaterThan(0);

  for (const scenario of withoutResources) {
    const card = report.card(scenario.displayName);
    await card.open();
    await expect(card.root.locator('.step-entry'), 'the card has built its steps').toHaveCount(scenario.steps.length);
    await expect(
      card.root.locator('.resource-matrix,.matrix-tools'),
      'scenarios without resources keep their normal list',
    ).toHaveCount(0);
  }
});

test('step titles have no number badges and follow the dependency gutter', async ({ openReport, page }) => {
  await openReport();
  await openEveryScenario(page);

  await expect(page.locator('.step-head .sx'), 'step titles have no number badges').toHaveCount(0);
  const insets = await titleInsetsAfterStatus(page);
  expect(insets.length, 'some step titles are visible').toBeGreaterThan(0);
  for (const inset of insets) {
    // 5-10px: the title follows the graph gutter without an empty number column.
    expect(inset).toBeGreaterThanOrEqual(5);
    expect(inset).toBeLessThanOrEqual(10);
  }
});

test('adjacent open scenarios keep 16px between their backgrounds', async ({ openReport, page }) => {
  await openReport();
  await openEveryScenario(page);

  const gaps = await gapsBetweenAdjacentOpenCards(page);
  expect(gaps.length).toBeGreaterThan(0);
  for (const gap of gaps) expectNear(gap, 16, { under: 1 }, 'gap between adjacent open scenarios');
});

for (const width of [1600, 560]) {
  test(`at ${width}px, step notes align with their titles inside the timing background`, async ({
    openReport,
    page,
  }) => {
    await openReport();
    await openEveryScenario(page);
    await page.setViewportSize({ width, height: 1100 });

    await expectNotesAlignedWithTitles(page);
  });
}

for (const theme of ['light', 'dark'] as const) {
  test(`every lane of a scenario has its own colour, even for resources of one type (${theme})`, async ({
    openReport,
    sample,
    page,
  }) => {
    const report = await openReport();
    await buildEveryScenario(page);
    await page.evaluate((value) => {
      document.documentElement.dataset.theme = value;
    }, theme);

    // Up to six lanes: the palette guarantees distinct colours that far.
    const scenarios = sample.scenarios.filter((each) => hasResources(each) && each.resources.length <= 6);
    expect(scenarios.length, 'the sample has scenarios with up to six lanes').toBeGreaterThan(0);
    let mostLanes = 0;
    for (const scenario of scenarios) {
      const colors = await laneColors(report.card(scenario.displayName).root.locator('.matrix-resource'));
      expect(colors.length, `${scenario.displayName} has lanes`).toBeGreaterThan(0);
      mostLanes = Math.max(mostLanes, colors.length);
      expect(new Set(colors).size, `distinct lane colours in ${scenario.displayName}`).toBe(colors.length);
    }
    expect(mostLanes, 'some scenario has several lanes to tell apart').toBeGreaterThan(1);
  });
}

test('a lane with one event draws no line', async ({ openReport, page }) => {
  await openReport();
  await openEveryScenario(page);

  const lanes = (await laneLines(page)).filter((lane) => lane.events === 1);
  expect(lanes.length, 'the sample has lanes with a single event').toBeGreaterThan(0);
  for (const lane of lanes) expect(lane.trackCells, `${lane.name}: a single event extends no line`).toBe(0);
});

test('a lane with several events draws a line that stops at its first and last events', async ({
  openReport,
  page,
}) => {
  await openReport();
  await openEveryScenario(page);

  const lanes = (await laneLines(page)).filter((lane) => lane.events > 1);
  expect(lanes.length, 'the sample has lanes with several events').toBeGreaterThan(0);
  for (const lane of lanes) {
    expect(lane.trackCells, `${lane.name}: several events have a connecting line`).toBeGreaterThan(0);
    // 1px of tolerance at each end.
    expect(lane.lineTop, `${lane.name}: the line starts no higher than the first event`).toBeGreaterThanOrEqual(
      lane.firstEventTop - 1,
    );
    expect(lane.lineBottom, `${lane.name}: the line ends no lower than the last event`).toBeLessThanOrEqual(
      lane.lastEventBottom + 1,
    );
  }
});

test('the scenario scrollbar is always there, so opening things never shifts the content width', async ({
  openReport,
  page,
}) => {
  const card = (await openReport()).card(SAMPLE.travelReminder);
  const panel = page.locator('#report-view-tests');
  const contentWidth = () => panel.evaluate((element) => element.clientWidth);
  expect(await panel.evaluate((element) => getComputedStyle(element).overflowY)).toBe('scroll');

  // A short window, so that opening a card makes the panel overflow.
  await page.setViewportSize({ width: 1600, height: 420 });
  const widthBefore = await contentWidth();
  await card.head.click();
  expect(await contentWidth(), 'expanding a scenario cannot shift the content width').toBe(widthBefore);
  await card.root.locator('.step-logs-toggle').first().click();
  expect(await contentWidth(), 'expanding step evidence cannot shift the content width').toBe(widthBefore);
});

// ---------------------------------------------------------------------------------------------
// Measurements used only by this file. Each runs in the page and returns plain numbers or strings.

/**
 * For every visible card head and step head: the distance from the timing's right edge to the
 * right border that encloses it. A step head outside the matrix sits in a step row that owns the
 * border; a head inside the matrix (and a card head) owns it itself.
 */
function timingInsets(page: Page): Promise<number[]> {
  return page.locator('.card-head,.step-head').evaluateAll((heads) =>
    heads
      .filter((head) => head.getBoundingClientRect().height > 0)
      .map((head) => {
        const time = head.querySelector('.dur,.dm');
        const boundary =
          head.matches('.step-head') && !head.closest('.resource-matrix') ? head.closest('.step-entry') : head;
        if (!time || !boundary) throw new Error('a visible head has no timing or no enclosing step row');
        return boundary.getBoundingClientRect().right - time.getBoundingClientRect().right;
      }),
  );
}

/**
 * For every visible step head: the gap between the status square and the title, less the part
 * of the dependency gutter beyond its 8px default (shifted by the dependency offset). What remains
 * is the title's own inset, which must not hide an empty number column.
 */
function titleInsetsAfterStatus(page: Page): Promise<number[]> {
  return page.locator('.step-head').evaluateAll((heads) =>
    heads
      .filter((head) => head.getBoundingClientRect().height > 0)
      .map((head) => {
        const titleElement = head.querySelector('.dn');
        const statusElement = head.querySelector('.scenario-status');
        if (!titleElement || !statusElement) throw new Error('a visible step head has no title or no status');
        const title = titleElement.getBoundingClientRect();
        const status = statusElement.getBoundingClientRect();
        const style = getComputedStyle(head);
        const gutter = parseFloat(style.getPropertyValue('--dependency-gutter')) || 8;
        const offset = parseFloat(style.getPropertyValue('--dependency-offset')) || 0;
        return title.left - status.right - (gutter - 8 - offset);
      }),
  );
}

/** The vertical gap between each open card and the open card right above it, once animations end. */
function gapsBetweenAdjacentOpenCards(page: Page): Promise<number[]> {
  return page.locator('.card:not(.collapsed)+.card:not(.collapsed)').evaluateAll(async (cards: CardElement[]) => {
    const above = (card: CardElement): CardElement => {
      // Trust boundary: the selector matched `card` as the sibling right after another .card.
      const previous = card.previousElementSibling as CardElement | null;
      if (!previous) throw new Error('an open card has no card above it');
      return previous;
    };
    const pairs = cards.flatMap((card) => [card, above(card)]);
    await Promise.all(
      pairs.map((card) => card.scenarioAnimation?.finished.catch(() => undefined) ?? Promise.resolve()),
    );
    return cards.map((card) => card.getBoundingClientRect().top - above(card).getBoundingClientRect().bottom);
  });
}

interface LaneLine {
  /** The scenario title and the lane's column, for messages. */
  name: string;
  /** How many of the lane's cells hold an event. */
  events: number;
  /** How many of its cells draw the lane line (.matrix-track). */
  trackCells: number;
  /** Where the line (the ::before of the first event's cell) starts. */
  lineTop: number;
  /** Where the line (the ::before of the last event's cell) ends. */
  lineBottom: number;
  /** Top of the first event. */
  firstEventTop: number;
  /** Bottom of the last event. */
  lastEventBottom: number;
}

/** Every lane with at least one event, in every matrix on the page (see LaneLine). */
function laneLines(page: Page): Promise<LaneLine[]> {
  return page.evaluate(() => {
    const boxOf = (cell: Element, selector: string): DOMRect => {
      const found = cell.querySelector(selector);
      if (!found) throw new Error(`a lane cell has no ${selector}`);
      return found.getBoundingClientRect();
    };
    const measureLane = (name: string, cells: HTMLElement[]) => {
      const events = cells.filter((cell) => cell.querySelector('.matrix-event'));
      const first = events.at(0);
      const last = events.at(-1);
      if (!first || !last) throw new Error(`lane ${name} has no event`);
      return {
        name,
        events: events.length,
        trackCells: cells.filter((cell) => cell.classList.contains('matrix-track')).length,
        lineTop: first.getBoundingClientRect().top + parseFloat(getComputedStyle(first, '::before').top),
        lineBottom: last.getBoundingClientRect().bottom - parseFloat(getComputedStyle(last, '::before').bottom),
        firstEventTop: boxOf(first, '.matrix-event').top,
        lastEventBottom: boxOf(last, '.matrix-event:last-child').bottom,
      };
    };
    const lanesOf = (matrix: Element) => {
      const card = matrix.closest('.card');
      if (!card) throw new Error('a matrix outside a card');
      const title = card.querySelector('.scenario-title')?.textContent ?? '';
      const cells = [...matrix.querySelectorAll<HTMLElement>('.matrix-cell')];
      return [...card.querySelectorAll<HTMLElement>('.matrix-resource')].map(
        ({ dataset: { resourceColumn: column } }) => ({
          name: `${title} / ${column}`,
          cells: cells.filter((cell) => cell.dataset.resourceColumn === column),
        }),
      );
    };
    const hasEvent = (cell: Element) => cell.querySelector('.matrix-event') !== null;
    return [...document.querySelectorAll('.resource-matrix')]
      .flatMap(lanesOf)
      .filter((lane) => lane.cells.some(hasEvent))
      .map((lane) => measureLane(lane.name, lane.cells));
  });
}

// ---------------------------------------------------------------------------------------------
// Reading the sample model (used only by this file).

/** A scenario gets a matrix when it declared resources or any step recorded an effect. */
const hasResources = (scenario: ReportScenario): boolean =>
  scenario.resources.length > 0 || scenario.steps.some((step) => step.effects.length > 0);
