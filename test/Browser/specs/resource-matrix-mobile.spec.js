// The matrix on a phone: lanes fold into the activity column, and the lanes popover makes every
// lane reachable within the narrow viewport.
const { test, expect, saveScreenshot } = require('../support/fixtures');
const { expectNoHorizontalPageScroll } = require('../support/layout');
const {
  MATRIX_VIEWPORT,
  SAMPLE,
  openEveryScenario,
  expectNotesAlignedWithTitles,
} = require('../support/resource-matrix');
const { isHitAtCenter } = require('../support/resource-matrix-measure');

const PHONE = { width: 390, height: 844 };

// Every card is opened on a desktop window first, then the window narrows to a phone, so the
// matrix must refit cards that are already laid out.
test.use({ viewport: MATRIX_VIEWPORT });

async function openOnPhone(openReport, page) {
  const report = await openReport();
  await openEveryScenario(page);
  await page.setViewportSize(PHONE);
  return report.card(SAMPLE.travelReminder);
}

test('on a phone the page does not scroll sideways', async ({ openReport, page }) => {
  await openOnPhone(openReport, page);
  await expectNoHorizontalPageScroll(page);
});

test('on a phone the lanes fold into the activity column, and notes stay with their titles', async ({
  openReport,
  page,
}) => {
  const card = await openOnPhone(openReport, page);
  await card.root.scrollIntoViewIfNeeded();

  await expect(page.locator('.card .matrix-compact').first()).toBeAttached();
  await expectNotesAlignedWithTitles(page);
});

test('on a phone the activity heading opens every lane in a popover that fits and scrolls', async ({
  openReport,
  page,
}) => {
  const card = await openOnPhone(openReport, page);
  await expect(page.locator('.card .matrix-compact').first()).toBeAttached();
  await card.root.evaluate((element) => element.scrollIntoView({ block: 'start' }));

  await card.root.locator('.matrix-summary-header').click();

  const lanes = page.locator('.matrix-lanes-popover:popover-open');
  await expect(lanes, 'phone users can open the full resource lanes').toBeVisible();
  expect(
    await lanes.evaluate((node) => node.getBoundingClientRect().right <= innerWidth),
    'the popover fits the viewport',
  ).toBe(true);
  await lanes.locator('.matrix-scroll').evaluate((node) => (node.scrollLeft = node.scrollWidth));
  const lastLane = lanes.locator('.matrix-resource').last();
  const lastLaneBox = await lastLane.evaluate((node) => {
    const { left, right } = node.getBoundingClientRect();
    return { left, right, viewportWidth: innerWidth };
  });
  expect(lastLaneBox.right, 'the last lane is reachable after scrolling').toBeGreaterThan(0);
  expect(lastLaneBox.left, 'the last lane is reachable after scrolling').toBeLessThan(lastLaneBox.viewportWidth);
  expect(await isHitAtCenter(lastLane), 'lane headers are visible and hit-testable after scrolling').toBe(true);

  await page.keyboard.press('Escape');
  await saveScreenshot(page, 'resource-matrix-mobile');
});
