// The Coverage view: a tree of scopes (run, assembly, namespace, type, method) beside a pane that
// shows the selected scope's branch flow, or a method's source.
import type { Locator, Page } from '@playwright/test';
import { test, expect, saveScreenshot, type OpenReportOptions } from '../support/fixtures.ts';
import { box, styleOf, expectNear, expectNoHorizontalPageScroll } from '../support/layout.ts';
import { BranchCategory, type ReportCoverageCounts, type ReportModel } from '../support/report-model.ts';
import type { ReportPage } from '../support/report-page.ts';

const OUTCOMES = ['covered', 'partial', 'uncovered', 'unknown'];

interface LogicScore {
  covered: number;
  measurable: number;
  counts: ReportCoverageCounts;
}

/** Covered and measurable branch counts of the Logic category, as the report shows them. */
function logicScore(model: ReportModel): LogicScore {
  if (!model.coverage) throw new Error('The sample report carries no coverage');
  const logic = model.coverage.categories.find((category) => category.category === BranchCategory.Logic);
  if (!logic) throw new Error('The sample coverage has no Logic category');
  const { counts } = logic;
  return { covered: counts.covered, measurable: counts.covered + counts.partial + counts.uncovered, counts };
}

const rows = (page: Page) => page.locator('.coverage-row');
const rowNames = (page: Page) => page.locator('.coverage-row .coverage-row-name').allTextContents();
const selectedRow = (page: Page) => page.locator('.coverage-row[aria-selected="true"]');
const flowFigure = (page: Page) => page.locator('.coverage-flow');

interface FlowMeasure {
  figureWidth: number;
  svgWidth: number;
  labelSize: string;
  treeSize: string;
}

/** The flow figure's width, the width its SVG is drawn at, and the type sizes of a label and the tree. */
async function measureFlow(page: Page): Promise<FlowMeasure> {
  const figure = flowFigure(page);
  const figureWidth = await figure.evaluate((element: HTMLElement) => element.clientWidth);
  const svgWidth = (await box(figure.locator('svg'))).width;
  const label = await styleOf(figure.locator('svg text:not(.coverage-flow-heading)').first(), 'font-size');
  const tree = await styleOf(page.locator('.coverage-tree'), 'font-size');
  return { figureWidth, svgWidth, labelSize: label['font-size'], treeSize: tree['font-size'] };
}

/** The flow draws once at a default width; a resize observer then redraws it at the pane's width. */
async function waitForFlowToFillItsPane(page: Page, { awayFrom }: { awayFrom?: number } = {}): Promise<void> {
  await expect
    .poll(async () => {
      const { figureWidth, svgWidth } = await measureFlow(page);
      const fills = Math.abs(svgWidth - figureWidth) <= 1;
      const moved = awayFrom === undefined || Math.abs(svgWidth - awayFrom) > 40;
      return fills && moved;
    })
    .toBe(true);
}

async function ariaLabelOf(locator: Locator): Promise<string> {
  const label = await locator.getAttribute('aria-label');
  if (label === null) throw new Error(`${locator.toString()} has no aria-label`);
  return label;
}

async function openCoverage(openReport: (options?: OpenReportOptions) => Promise<ReportPage>): Promise<ReportPage> {
  const report = await openReport();
  await report.openCoverageTab();
  return report;
}

test('the sample report collects coverage of the sample assembly only', ({ sample }) => {
  expect(sample.coverage?.status).toBe('available');
  const assemblies = [...new Set(sample.coverage?.types.map((type) => type.assembly))];
  expect(assemblies, 'testconfig.json limits coverage to the sample').toEqual(['AppointmentTests']);
  const { measurable, counts } = logicScore(sample);
  expect(measurable, 'the sample has measurable logic branches').toBeGreaterThan(0);
  // Read as an open record: the retired field this guards against is not in ReportCoverageCounts.
  const reported: Record<string, unknown> = { ...counts };
  expect(reported.decisionMeasurable, 'the report carries the four outcome counts only').toBeUndefined();
});

test('the tree opens on the whole run, scored like the header', async ({ openReport, sample, page }) => {
  await openCoverage(openReport);
  const { covered, measurable } = logicScore(sample);

  expect(await rowNames(page)).toEqual(['Whole run', 'AppointmentTests']);
  await expect(selectedRow(page).locator('.coverage-row-name')).toHaveText('Whole run');
  await expect(page.locator('.coverage-row[aria-level="1"] .coverage-row-score')).toHaveText(
    `${covered}/${measurable}`,
  );
  await expect(page.locator('.coverage-scope-overview > h3 + .coverage-flow')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Assemblies covered 1' })).toBeVisible();
});

test('the flow fills its pane at 1:1, keeping body text size, and follows the splitter', async ({
  openReport,
  page,
}) => {
  await openCoverage(openReport);

  await waitForFlowToFillItsPane(page);
  const before = await measureFlow(page);
  expectNear(before.svgWidth, before.figureWidth, { within: 1 }, 'the flow spans the pane');
  expect(before.labelSize, 'flow labels use the body text size').toBe(before.treeSize);
  await saveScreenshot(page, 'scope');

  await page.locator('.coverage-splitter').focus();
  for (let press = 0; press < 6; press++) await page.keyboard.press('ArrowLeft');

  await waitForFlowToFillItsPane(page, { awayFrom: before.svgWidth });
  const after = await measureFlow(page);
  expectNear(after.svgWidth, after.figureWidth, { within: 1 }, 'the flow follows the splitter');
});

test('arrow keys walk down to a method with its own flow and file review', async ({ openReport, page }) => {
  await openCoverage(openReport);

  await rows(page).first().focus();
  await page.keyboard.press('ArrowDown');
  await expect(selectedRow(page).locator('.coverage-row-name')).toHaveText('AppointmentTests');
  // From the assembly (level 2) to a method (level 5): Right opens a row, Right again enters it.
  for (let level = 2; level < 5; level++) {
    await page.keyboard.press('ArrowRight');
    await page.keyboard.press('ArrowRight');
  }

  await expect(selectedRow(page)).toHaveAttribute('aria-level', '5');
  await expect(flowFigure(page)).toBeVisible();
  await expect(page.locator('.coverage-review-file summary').first()).toBeVisible();
  expect(await page.locator('.coverage-source-line').count(), 'method source is rendered').toBeGreaterThan(0);
  expect(await page.locator('[class^="coverage-execution-"]').count(), 'execution evidence is marked').toBeGreaterThan(
    0,
  );

  await page.keyboard.press('Home');
  await expect(selectedRow(page).locator('.coverage-row-name')).toHaveText('Whole run');
});

test('sorting by a column orders each level and reports its direction', async ({ openReport, page }) => {
  await openCoverage(openReport);
  // Namespaces (level 3) show once the assembly is open.
  await rows(page).first().focus();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('ArrowRight');
  await expect(page.locator('.coverage-row[aria-level="2"]')).toHaveAttribute('aria-expanded', 'true');

  const notCovered = page.locator('.coverage-tree-heading.coverage-cell-missed');
  await notCovered.locator('button').click();

  await expect(notCovered).toHaveAttribute('aria-sort', 'descending');
  const missedCounts = (
    await page.locator('.coverage-row[aria-level="3"] .coverage-cell-missed').allTextContents()
  ).map((text) => (text === '—' ? 0 : Number(text)));
  expect(missedCounts.length, 'more than one namespace, so the order means something').toBeGreaterThan(1);
  expect(missedCounts).toEqual(missedCounts.toSorted((a, b) => b - a));
});

test('a band in the flow filters the tree to scopes with branches in it, until cleared', async ({
  openReport,
  page,
}) => {
  await openCoverage(openReport);
  await rows(page).first().focus();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('ArrowRight');
  const rowCountUnfiltered = await rows(page).count();

  const band = page.locator('.coverage-flow-link[aria-label^="Logic → Not covered"]');
  const bandLabel = await ariaLabelOf(band);
  await band.click();

  // The band's label ends with its branch count, which the filter label leaves out.
  await expect(page.locator('.coverage-tree-filter-label')).toHaveText(bandLabel.replace(/: [\d,]+ branches$/, ''));
  await expect(page.locator('.coverage-flow-link[aria-pressed="true"]')).toHaveCount(1);
  const rowCountFiltered = await rows(page).count();
  expect(rowCountFiltered, 'scopes without uncovered logic are hidden').toBeLessThan(rowCountUnfiltered);
  const missedLeft = await page.locator('.coverage-row[aria-level="3"] .coverage-cell-missed').allTextContents();
  expect(missedLeft.length, 'some namespaces with uncovered logic are left').toBeGreaterThan(0);
  for (const missed of missedLeft) {
    expect(missed, 'every namespace left has uncovered branches').not.toBe('—');
  }
  await saveScreenshot(page, 'band');

  await page.getByRole('button', { name: 'Clear filter' }).click();
  await expect(rows(page)).toHaveCount(rowCountUnfiltered);
});

test('the outcome column shows the four outcomes and nothing else', async ({ openReport, page }) => {
  await openCoverage(openReport);

  const outcomes = await page
    .locator('.coverage-flow svg g rect[class^="coverage-flow-status-"]')
    .evaluateAll((rects) =>
      rects.map((rect) => (rect.getAttribute('class') ?? '').replace('coverage-flow-status-', '')),
    );
  expect(outcomes.length).toBeGreaterThan(0);
  for (const outcome of outcomes) expect(OUTCOMES).toContain(outcome);
  // Wording from the retired outcome model must not come back.
  await expect(page.locator('text=/Not reached|decision paths tested|undetermined|Library checks/')).toHaveCount(0);
});

test('collector notes open from the caption', async ({ openReport, page }) => {
  await openCoverage(openReport);

  await page.getByRole('button', { name: /Assemblies covered/ }).click();

  await expect(
    page
      .locator('.coverage-collection section')
      .filter({ has: page.getByRole('heading', { name: 'Roots', exact: true }) })
      .getByRole('link', { name: 'AppointmentTests', exact: true }),
  ).toBeVisible();
});

// The view is laid out at desktop width first and then narrowed, so it must reflow a page that is
// already drawn (the flow redraws itself for the narrower pane).
test('narrowed to a phone, the tree sits above the pane, without sideways page scrolling', async ({
  openReport,
  page,
}) => {
  await openCoverage(openReport);
  await waitForFlowToFillItsPane(page);
  const desktopWidth = (await measureFlow(page)).svgWidth;

  await page.setViewportSize({ width: 390, height: 844 });
  // The flow redraws for the narrower pane (it keeps a minimum width and scrolls inside its figure).
  await expect
    .poll(async () => (await measureFlow(page)).svgWidth, 'the flow redraws for the phone')
    .not.toBe(desktopWidth);

  await expectNoHorizontalPageScroll(page);
  const tree = await box(page.locator('.coverage-tree-pane'));
  const pane = await box(page.locator('.coverage-preview'));
  expect(tree.bottom, 'tree ends above the pane').toBeLessThanOrEqual(pane.top + 1);
  await saveScreenshot(page, 'mobile');
});

test('dark mode renders with the dark palette (screenshot for review)', async ({ openReport, page }) => {
  await page.emulateMedia({ colorScheme: 'dark' });
  await openCoverage(openReport);

  await expect(rows(page).first(), 'the coverage tree renders').toBeVisible();
  const background = await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--bg'));
  expect(background.trim(), 'the dark palette is in use').toBe('#0d1117');
  await saveScreenshot(page, 'dark');
});
