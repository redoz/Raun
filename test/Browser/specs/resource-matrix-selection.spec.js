// Interacting with the matrix of the travel reminder: connections from inputs to the action that
// used them, selecting a lane, and inspecting (and copying from) an event's captured snapshot.
const { expectNear } = require('../support/layout');
const { test, expect } = require('../support/fixtures');
const {
  MATRIX_VIEWPORT,
  SAMPLE,
  scenarioNamed,
  effectsOf,
  openEveryScenario,
  stepRowOf,
} = require('../support/resource-matrix');
const {
  STRAIGHT_PATH,
  connectionShape,
  connectionLanesAgainstSource,
  lifelinePosition,
  stepAnimationSettled,
  isAboveEverything,
  focusedSnapshot,
  recordClipboard,
  lastCopied,
} = require('../support/resource-matrix-measure');

test.use({ viewport: MATRIX_VIEWPORT });

/** The report with every card open, as a reader who opened them all sees it; and the travel reminder. */
async function everyScenarioOpen(openReport, page) {
  const report = await openReport();
  await openEveryScenario(page);
  return report.card(SAMPLE.travelReminder);
}

const inspector = (page) => page.locator('.resource-hover');
const showEditEvidence = (scope) => scope.getByRole('button', { name: /^Update Patient:.*Show evidence/ });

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
    // Give a pending hide time to happen.
    await page.waitForTimeout(100);

    expect(await popup.isVisible()).toBe(true);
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

    expect(await focusedSnapshot(page)).toBe(edit.data);
  });
});

test('the snapshot inspector copies property names, string values and the whole object, with feedback that moves nothing', async ({
  openReport,
  sample,
  page,
}) => {
  const card = await everyScenarioOpen(openReport, page);
  const edit = effectsOf(scenarioNamed(sample, SAMPLE.travelReminder)).find((effect) => effect.effect === 'Update');
  await showEditEvidence(card.root).click();
  await recordClipboard(page);
  const property = inspector(page).locator('.resource-json-key').first();
  const propertyName = JSON.parse(await property.textContent());

  await test.step('one click copies the raw property name', async () => {
    await property.click();
    expect(await lastCopied(page)).toBe(propertyName);
    await expect(property).toHaveAttribute('data-copy-state', 'copied');
  });
  await test.step('keyboard activation copies a raw string value', async () => {
    await property.click();
    const value = inspector(page).locator('.resource-json-string').first();
    const valueText = JSON.parse(await value.textContent());
    await value.focus();
    await value.press('Enter');
    expect(await lastCopied(page)).toBe(valueText);
  });
  await test.step('the whole object copies as formatted JSON, and the popup does not move', async () => {
    const boxBefore = await inspector(page).boundingBox();
    await inspector(page).getByRole('button', { name: 'Copy entire object' }).click();
    const whole = await lastCopied(page);
    expect(JSON.parse(whole), 'the copy keeps the complete captured evidence').toEqual(JSON.parse(edit.data));
    expect(whole, 'the copy is formatted').toContain('\n');
    expect(await inspector(page).boundingBox(), 'copy feedback does not move or resize the popup').toEqual(boxBefore);
  });
  await test.step('the copy feedback resets, restoring the original tooltip', async () => {
    // The feedback must be gone 1.7s after the last copy, so this checks at that moment rather than waiting.
    await page.waitForTimeout(1700);
    expect(await inspector(page).locator('[data-copy-state]').count()).toBe(0);
    expect(await property.getAttribute('title')).toBe(`Copy property name: ${propertyName}`);
  });
  await inspector(page).screenshot({ path: test.info().outputPath('resource-inspector.png') });
});

test('matrix cards render (screenshots for review)', async ({ openReport, page }) => {
  const report = await openReport();
  await openEveryScenario(page);
  const shots = [
    [SAMPLE.travelReminder, 'resource-matrix-desktop'],
    [SAMPLE.bulkImport, 'resource-matrix-colors'],
    [SAMPLE.reschedule, 'resource-matrix-resources'],
  ];
  for (const [title, name] of shots) {
    await report.card(title).root.screenshot({ path: test.info().outputPath(`${name}.png`) });
  }
});
