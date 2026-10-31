// Interacting with the matrix of the travel reminder: connections from inputs to the action that
// used them, selecting a lane, and inspecting (and copying from) an event's captured snapshot.
import type { Locator, Page } from '@playwright/test';
import { test, expect, type OpenReport } from '../support/fixtures.ts';
import { expectNear } from '../support/layout.ts';
import { stepAnimationSettled, type ScenarioCard } from '../support/report-page.ts';
import { SAMPLE, scenarioNamed } from '../support/sample-scenarios.ts';
import { MATRIX_VIEWPORT, defined, effectsOf, openEveryScenario, stepRowOf } from '../support/resource-matrix.ts';
import { STRAIGHT_PATH, focusedSnapshot, PATH_START } from '../support/resource-matrix-measure.ts';

test.use({ viewport: MATRIX_VIEWPORT });

declare global {
  interface Window {
    /** What the report copied, in order, once recordClipboard has replaced the clipboard. */
    resourceCopies?: string[];
  }
}

/** The report with every card open, as a reader who opened them all sees it; and the travel reminder. */
async function everyScenarioOpen(openReport: OpenReport, page: Page): Promise<ScenarioCard> {
  const report = await openReport();
  await openEveryScenario(page);
  return report.card(SAMPLE.travelReminder);
}

const inspector = (page: Page): Locator => page.locator('.resource-hover');
const showEditEvidence = (scope: Locator): Locator =>
  scope.getByRole('button', { name: /^Update Patient:.*Show evidence/ });

test.describe('connections', () => {
  test('connect resource inputs to the action, straight across the full row, before anything is selected', async ({
    openReport,
    page,
  }) => {
    await everyScenarioOpen(openReport, page);
    const connection = page.locator('.matrix-connection').first();

    await expect(connection, 'resource inputs connect to Create before selecting a resource').toBeVisible();
    expect(await connection.getAttribute('aria-label'), 'connections describe the actual input').toMatch(
      /Patient|Slot/,
    );
    const shape = await connectionShape(connection);
    expectNear(shape.height, shape.rowHeight, { under: 1 }, 'a connection is as tall as its row');
    expect(shape.path, 'straight routing behind resource labels').toMatch(STRAIGHT_PATH);
  });

  test("stay level with the action's badge when the step's logs open", async ({ openReport, page }) => {
    await everyScenarioOpen(openReport, page);
    const connection = page.locator('.matrix-connection').first();

    await connection.locator('xpath=..').locator('.step-logs-toggle').click();
    await stepAnimationSettled(stepRowOf(connection));

    // The row grows with the logs; the connections must not drift to the new row midpoint.
    const lanes = await connectionLanesAgainstSource(connection);
    expectNear(lanes.height, lanes.rowHeight, { under: 1 }, 'the connection still spans its row');
    expectNear(lanes.laneCenter, lanes.sourceCenter, { under: 1 }, 'the connections stay centred on the badge');
  });

  test('lane lines continue alongside logs, centred on their lane', async ({ openReport, page }) => {
    await everyScenarioOpen(openReport, page);
    const continuations = page.locator('.matrix-continuation.matrix-track');

    expect(await continuations.count(), 'resource lifelines continue alongside logs').toBeGreaterThan(0);
    const { lineLeft, halfWidth } = await lifelinePosition(continuations.first());
    expectNear(lineLeft, halfWidth, { under: 1 }, 'the lifeline stays centred on its lane');
  });
});

test.describe('selecting a lane', () => {
  test('offers no Clear selection control (a click elsewhere or Escape clears it)', async ({ openReport, page }) => {
    await everyScenarioOpen(openReport, page);
    await expect(page.locator('.matrix-clear')).toHaveCount(0);
  });

  test('by keyboard highlights the rows touching it and marks related lanes, without a lineage row', async ({
    openReport,
    page,
  }) => {
    const card = await everyScenarioOpen(openReport, page);
    const lane = card.root.locator('.matrix-resource').first();

    await lane.focus();
    await lane.press('Enter');

    await expect(lane).toHaveAttribute('aria-pressed', 'true');
    expect(await card.root.locator('.matrix-related').count(), 'rows touching the resource are marked').toBeGreaterThan(
      0,
    );
    await expect(card.root.locator('.matrix-lineage'), 'relationships never add a separate row').toHaveCount(0);
    expect(
      await card.root.locator('.matrix-resource.matrix-reference').count(),
      'related lanes are marked',
    ).toBeGreaterThan(0);
    expect(await lane.getAttribute('title'), 'relationship details stay on the heading').toMatch(/Patient|Slot/);
  });

  test('is cleared by a click outside', async ({ openReport, page }) => {
    const card = await everyScenarioOpen(openReport, page);
    const lane = card.root.locator('.matrix-resource').first();
    await lane.focus();
    await lane.press('Enter');

    await page.locator('body').dispatchEvent('click');

    await expect(lane).toHaveAttribute('aria-pressed', 'false');
  });

  test('is cleared by Escape', async ({ openReport, page }) => {
    const card = await everyScenarioOpen(openReport, page);
    const lane = card.root.locator('.matrix-resource').first();

    await lane.click();
    await lane.press('Escape');

    await expect(lane).toHaveAttribute('aria-pressed', 'false');
  });
});

test.describe("an event's snapshot inspector", () => {
  test('opens on click, in the top layer, without expanding the step', async ({ openReport, page }) => {
    const card = await everyScenarioOpen(openReport, page);
    const event = card.root.locator('.matrix-event').first();

    await event.click();

    expect(await stepRowOf(event).getAttribute('class'), 'selecting an event does not expand its step').not.toContain(
      'open',
    );
    const popup = card.root.locator('.resource-hover');
    await expect(popup, 'event selection opens snapshot inspection').toBeVisible();
    expect(await popup.evaluate((element) => element.matches(':popover-open')), 'promoted to the top layer').toBe(true);
    expect(await isAboveEverything(popup), 'stays above scenario cells and other stacking contexts').toBe(true);
  });

  test('stays open while the pointer moves into it, so its copy actions are reachable', async ({
    openReport,
    page,
  }) => {
    const card = await everyScenarioOpen(openReport, page);
    await card.root.locator('.matrix-event').first().click();
    const popup = card.root.locator('.resource-hover');

    await popup.hover();
    // A hide scheduled by leaving the event would land within 100ms; the check is that it did not.
    // eslint-disable-next-line playwright/no-wait-for-timeout -- the fixed delay is the time a pending hide gets.
    await page.waitForTimeout(100);

    await expect(popup).toBeVisible();
  });

  test("an action's evidence button focuses the event's snapshot, not a title reference", async ({
    openReport,
    sample,
    page,
  }) => {
    const card = await everyScenarioOpen(openReport, page);
    const edit = effectsOf(scenarioNamed(sample, SAMPLE.travelReminder)).find((effect) => effect.effect === 'Update');
    expect(edit?.data, 'the sample captures a snapshot of the edit').toBeTruthy();

    await showEditEvidence(card.root).click();

    expect(await focusedSnapshot(page)).toBe(edit?.data);
  });
});

test('the snapshot inspector copies property names, string values and the whole object, with feedback that moves nothing', async ({
  openReport,
  sample,
  page,
}) => {
  const card = await everyScenarioOpen(openReport, page);
  const edit = effectsOf(scenarioNamed(sample, SAMPLE.travelReminder)).find((effect) => effect.effect === 'Update');
  const editData = defined(edit?.data ?? undefined, 'a captured snapshot of the first Update');
  await showEditEvidence(card.root).click();
  await recordClipboard(page);
  const property = inspector(page).locator('.resource-json-key').first();
  const propertyName = await jsonStringIn(property);

  await test.step('one click copies the raw property name', async () => {
    await property.click();
    expect(await lastCopied(page)).toBe(propertyName);
    await expect(property).toHaveAttribute('data-copy-state', 'copied');
  });

  await test.step('keyboard activation copies a raw string value', async () => {
    await property.click();
    const value = inspector(page).locator('.resource-json-string').first();
    const valueText = await jsonStringIn(value);
    await value.focus();
    await value.press('Enter');
    expect(await lastCopied(page)).toBe(valueText);
  });

  await test.step('the whole object copies as formatted JSON, and the popup does not move', async () => {
    const boxBefore = await inspector(page).boundingBox();
    await inspector(page).getByRole('button', { name: 'Copy entire object' }).click();
    const whole = defined(await lastCopied(page), 'a copy of the whole object');
    expect(JSON.parse(whole), 'the copy keeps the complete captured evidence').toEqual(JSON.parse(editData));
    expect(whole, 'the copy is formatted').toContain('\n');
    expect(await inspector(page).boundingBox(), 'copy feedback does not move or resize the popup').toEqual(boxBefore);
  });

  await test.step('the copy feedback resets, restoring the original tooltip', async () => {
    // The feedback must be gone 1.7s after the last copy, so this checks at that moment rather than waiting.
    // eslint-disable-next-line playwright/no-wait-for-timeout -- the 1.7s deadline itself is what is checked.
    await page.waitForTimeout(1700);
    expect(await copyFeedbackNow(inspector(page))).toEqual({
      feedback: 0,
      propertyTitle: `Copy property name: ${propertyName}`,
    });
  });

  await inspector(page).screenshot({ path: test.info().outputPath('resource-inspector.png') });
});

test('matrix cards render (screenshots for review)', async ({ openReport, page }) => {
  const report = await openReport();
  await openEveryScenario(page);
  const shots: [string, string][] = [
    [SAMPLE.travelReminder, 'resource-matrix-desktop'],
    [SAMPLE.bulkImport, 'resource-matrix-colors'],
    [SAMPLE.reschedule, 'resource-matrix-resources'],
  ];
  for (const [title, name] of shots) {
    const card = report.card(title).root;
    await expect(card.locator('.resource-matrix'), `${title} shows its matrix`).toBeVisible();
    await card.screenshot({ path: test.info().outputPath(`${name}.png`) });
  }
});

/**
 * At this instant, without retrying: how many elements of the inspector still show copy feedback,
 * and the tooltip of its first property name.
 */
function copyFeedbackNow(inspectorPopup: Locator): Promise<{ feedback: number; propertyTitle: string | null }> {
  return inspectorPopup.evaluate((popup) => ({
    feedback: popup.querySelectorAll('[data-copy-state]').length,
    propertyTitle: popup.querySelector('.resource-json-key')?.getAttribute('title') ?? null,
  }));
}

/** The string a JSON token of the inspector (a quoted property name or string value) shows. */
async function jsonStringIn(token: Locator): Promise<string> {
  const text = await token.textContent();
  if (text === null) throw new Error(`${token.toString()} has no text`);
  // Trust boundary: the inspector renders keys and string values as JSON string literals.
  return JSON.parse(text) as string;
}

// ---------------------------------------------------------------------------------------------
// Measurements used only by this file. Each runs in the page and returns plain numbers or strings.

/** A connection's height against its row's, and its path. */
function connectionShape(connection: Locator): Promise<{ height: number; rowHeight: number; path: string | null }> {
  return connection.evaluate((svg: SVGGraphicsElement) => {
    const row = svg.closest('.matrix-row');
    if (!row) throw new Error('a connection outside a matrix row');
    return {
      height: svg.getBoundingClientRect().height,
      rowHeight: row.clientHeight,
      path: svg.querySelector('path')?.getAttribute('d') ?? null,
    };
  });
}

/**
 * Where a row's connections run: the mean start height of all of them, against the centre of the
 * row's first matrix cell (both relative to the row's top); plus this connection's and the row's
 * heights.
 */
interface ConnectionLanes {
  height: number;
  rowHeight: number;
  /** Mean start height of the row's connections, from the row's top. */
  laneCenter: number;
  /** Centre of the row's first matrix cell, from the row's top. */
  sourceCenter: number;
}

function connectionLanesAgainstSource(connection: Locator): Promise<ConnectionLanes> {
  return connection.evaluate((svg: SVGGraphicsElement, pattern) => {
    const row = svg.closest('.matrix-row');
    const sourceCell = row?.querySelector('.matrix-cell');
    if (!row || !sourceCell) throw new Error('a connection outside a matrix row with a cell');
    const bounds = row.getBoundingClientRect();
    const source = sourceCell.getBoundingClientRect();
    const starts = Array.from(row.querySelectorAll('.matrix-connection'), (each) => {
      const path = each.querySelector('path')?.getAttribute('d') ?? '';
      const start = new RegExp(pattern).exec(path);
      if (!start) throw new Error(`connection path '${path}' does not start with a move`);
      return Number(start[2]);
    });
    return {
      height: svg.getBoundingClientRect().height,
      rowHeight: row.clientHeight,
      laneCenter: starts.reduce((sum, y) => sum + y, 0) / starts.length,
      sourceCenter: (source.top + source.bottom) / 2 - bounds.top,
    };
  }, PATH_START.source);
}

/** The lane line's (::before) left offset in a continuation cell, and half the cell's width. */
function lifelinePosition(cell: Locator): Promise<{ lineLeft: number; halfWidth: number }> {
  return cell.evaluate((element) => ({
    lineLeft: parseFloat(getComputedStyle(element, '::before').left),
    halfWidth: element.clientWidth / 2,
  }));
}

/**
 * Whether the element is what a click at its centre would hit even with a transparent full-page
 * cover at the highest z-index: true only for an element in the browser's top layer.
 */
function isAboveEverything(locator: Locator): Promise<boolean> {
  return locator.evaluate((element) => {
    const cover = document.createElement('div');
    cover.style.cssText = 'position:fixed;inset:0;z-index:2147483647;background:transparent';
    document.body.appendChild(cover);
    try {
      const rect = element.getBoundingClientRect();
      return element.contains(document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2));
    } finally {
      cover.remove();
    }
  });
}

/** Replaces navigator.clipboard with one that records what the report copies. */
const recordClipboard = (page: Page): Promise<void> =>
  page.evaluate(() => {
    const copies: string[] = [];
    window.resourceCopies = copies;
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: {
        writeText: (text: string) => {
          copies.push(text);
          return Promise.resolve();
        },
      },
    });
  });

/** The text the report copied last (after recordClipboard). */
const lastCopied = (page: Page): Promise<string | undefined> => page.evaluate(() => window.resourceCopies?.at(-1));
