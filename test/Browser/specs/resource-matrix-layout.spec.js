// The resource matrix in the default view: which cards get one, what it keeps of every step, and
// how its columns, rows, notes, timings and lane lines line up.
const { expectNear } = require('../support/layout');
const { test, expect } = require('../support/fixtures');
const { box, boxes } = require('../support/layout');
const {
  MATRIX_VIEWPORT,
  SAMPLE,
  hasResources,
  effectsOf,
  buildEveryScenario,
  openEveryScenario,
  expectNotesAlignedWithTitles,
} = require('../support/resource-matrix');
const {
  timingInsets,
  titleInsetsAfterStatus,
  gapsBetweenAdjacentOpenCards,
  laneColors,
  laneLineProblems,
} = require('../support/resource-matrix-measure');

test.use({ viewport: MATRIX_VIEWPORT });

/** Every timing keeps at least 12px of space before the right border that encloses it. */
async function expectTimingsInsetFromTheRight(page) {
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
  for (const heading of await boxes(card.root.locator('.matrix-resource'))) {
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
  const lastRow = (await boxes(card.root.locator('.matrix-row'))).at(-1);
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
    const stepIds = await rows.evaluateAll((entries) => entries.map((entry) => entry.dataset.step));
    expect(stepIds, 'registration order is preserved').toEqual(scenario.steps.map((step) => step.stepId));
    if (!hasResources(scenario)) {
      await expect(
        card.root.locator('.resource-matrix,.matrix-tools'),
        'scenarios without resources keep their normal list',
      ).toHaveCount(0);
    }
  }
});

test('step titles have no number badges and follow the dependency gutter', async ({ openReport, page }) => {
  await openReport();
  await openEveryScenario(page);

  await expect(page.locator('.step-head .sx'), 'step titles have no number badges').toHaveCount(0);
  for (const inset of await titleInsetsAfterStatus(page)) {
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

for (const theme of ['light', 'dark']) {
  test(`every lane of a scenario has its own colour, even for resources of one type (${theme})`, async ({
    openReport,
    sample,
    page,
  }) => {
    const report = await openReport();
    await buildEveryScenario(page);
    await page.evaluate((value) => (document.documentElement.dataset.theme = value), theme);

    // Up to six lanes: the palette guarantees distinct colours that far.
    for (const scenario of sample.scenarios.filter((each) => hasResources(each) && each.resources.length <= 6)) {
      const colors = await laneColors(report.card(scenario.displayName).root.locator('.matrix-resource'));
      expect(new Set(colors).size, `distinct lane colours in ${scenario.displayName}`).toBe(colors.length);
    }
  });
}

test('lane lines stop at their first and last events', async ({ openReport, page }) => {
  await openReport();
  await openEveryScenario(page);

  expect(await laneLineProblems(page)).toEqual([]);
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
