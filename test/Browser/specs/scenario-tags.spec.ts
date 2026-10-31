// The tag filter: a bar of every tag in the run, chips on each card, and the selection kept in the URL.
import type { Page } from '@playwright/test';
import { test, expect, saveScreenshot } from '../support/fixtures.ts';
import { expectNoHorizontalPageScroll } from '../support/layout.ts';
import type { ReportModel, ReportScenario } from '../support/report-model.ts';

// The sample tags every scenario suite=appointments, the booking class area=booking, the two bulk
// imports area=users + owner=identity (through [UserImport]), and the lifecycle class area=lifecycle.
const tagsOf = (scenario: ReportScenario): string[] => (scenario.tags ?? []).map((tag) => `${tag.key}:${tag.value}`);
const titlesOf = (scenarios: ReportScenario[]): string[] => scenarios.map((scenario) => scenario.displayName);
const titlesTagged = (model: ReportModel, tag: string): string[] =>
  titlesOf(model.scenarios.filter((scenario) => tagsOf(scenario).includes(tag)));

const filterOption = (page: Page, tag: string) => page.locator(`.tag-filter-option[data-tag="${tag}"]`);
const selectedTags = (page: Page) =>
  page
    .locator('.tag-filter-option[aria-pressed="true"]')
    .evaluateAll((options: HTMLElement[]) => options.map((o) => o.dataset.tag));
const tagsInUrl = (page: Page): string[] => new URL(page.url()).searchParams.getAll('tag');

test('the sample carries the tags these checks rely on', ({ sample }) => {
  expect(titlesTagged(sample, 'area:users')).toEqual(['bulk user import', 'bulk user import via LINQ']);
  expect(titlesTagged(sample, 'area:lifecycle').length).toBeGreaterThan(0);
  expect(titlesTagged(sample, 'suite:appointments'), 'the assembly tag reaches every scenario').toEqual(
    titlesOf(sample.scenarios),
  );
});

test('the bar offers every tag once, with nothing selected and every scenario shown', async ({
  openReport,
  sample,
  page,
}) => {
  const report = await openReport();

  const offered = await page
    .locator('.tag-filter-option')
    .evaluateAll((options: HTMLElement[]) => options.map((o) => o.dataset.tag));
  expect(offered.toSorted()).toEqual([...new Set(sample.scenarios.flatMap(tagsOf))].toSorted());
  expect(await selectedTags(page)).toEqual([]);
  expect(await report.visibleScenarioTitles()).toEqual(titlesOf(sample.scenarios));
  await expect(page.locator('.tag-filter-clear')).toBeHidden();
});

test('a card shows its own tags, but not a tag every scenario shares', async ({ openReport, page }) => {
  const report = await openReport();

  const chips = report.card('bulk user import').root.locator('.scenario-tag');
  expect((await chips.allTextContents()).toSorted()).toEqual(['area: booking', 'area: users', 'owner: identity']);
  await expect(page.locator('.scenario-tag[data-tag="suite:appointments"]')).toHaveCount(0);
});

test('picking a tag keeps only the scenarios carrying it and writes it into the URL', async ({
  openReport,
  sample,
  page,
}) => {
  const report = await openReport({ query: '?theme=dark' });

  await filterOption(page, 'area:users').click();

  expect(await report.visibleScenarioTitles()).toEqual(titlesTagged(sample, 'area:users'));
  expect(tagsInUrl(page)).toEqual(['area:users']);
  expect(new URL(page.url()).searchParams.get('theme'), 'other URL parameters survive').toBe('dark');
  await expect(page.locator('.tag-filter-count')).toHaveText(`Showing 2 of ${sample.scenarios.length} scenarios`);
  // A class with nothing left to show hides its heading too.
  await expect(page.locator('.tests-narrative .group:visible', { hasText: 'Appointment lifecycle' })).toHaveCount(0);
});

test('a second tag widens the selection to scenarios with either tag', async ({ openReport, sample, page }) => {
  const report = await openReport();

  await filterOption(page, 'area:users').click();
  await filterOption(page, 'area:lifecycle').click();

  const users = titlesTagged(sample, 'area:users');
  const lifecycle = titlesTagged(sample, 'area:lifecycle');
  const either = titlesOf(sample.scenarios).filter((title) => users.includes(title) || lifecycle.includes(title));
  expect(await report.visibleScenarioTitles()).toEqual(either);
  expect(tagsInUrl(page).toSorted()).toEqual(['area:lifecycle', 'area:users']);
  await saveScreenshot(page, 'filtered');
});

test('reloading the URL the filter wrote restores the selection', async ({ openReport, page }) => {
  const report = await openReport();
  await filterOption(page, 'area:users').click();
  await filterOption(page, 'area:lifecycle').click();
  const shownBeforeReload = await report.visibleScenarioTitles();

  await page.reload();

  expect((await selectedTags(page)).toSorted()).toEqual(['area:lifecycle', 'area:users']);
  expect(await report.visibleScenarioTitles()).toEqual(shownBeforeReload);
});

test('clearing the filter shows every scenario and takes the tags out of the URL', async ({
  openReport,
  sample,
  page,
}) => {
  const report = await openReport({ query: '?tag=area:users' });

  await page.locator('.tag-filter-clear').click();

  expect(await report.visibleScenarioTitles()).toEqual(titlesOf(sample.scenarios));
  expect(tagsInUrl(page)).toEqual([]);
});

test('a chip on a card toggles the same filter and leaves the card as it was', async ({ openReport, sample }) => {
  const report = await openReport();
  const card = report.card('bulk user import');
  const chip = card.root.locator('.scenario-tag[data-tag="owner:identity"]');
  const collapsedBefore = await card.isCollapsed();

  await chip.click();
  expect(await report.visibleScenarioTitles()).toEqual(titlesTagged(sample, 'owner:identity'));
  expect(await card.isCollapsed(), 'a chip click does not open or close the card').toBe(collapsedBefore);
  await expect(chip).toHaveAttribute('aria-pressed', 'true');

  await chip.click();
  expect(await report.visibleScenarioTitles()).toEqual(titlesOf(sample.scenarios));
});

test("a tag from another run's URL stays selectable, matches nothing, and goes once deselected", async ({
  openReport,
  sample,
  page,
}) => {
  const report = await openReport({ query: '?tag=area:gone' });

  expect(await selectedTags(page)).toEqual(['area:gone']);
  expect(await report.visibleScenarioTitles()).toEqual([]);
  await expect(page.locator('.tag-filter-count')).toHaveText(/^Showing 0 of /);

  await filterOption(page, 'area:gone').click();
  expect(await report.visibleScenarioTitles()).toEqual(titlesOf(sample.scenarios));
  await expect(filterOption(page, 'area:gone')).toHaveCount(0);
});

test('at phone width the bar wraps instead of scrolling the page sideways', async ({ openReport, page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await openReport();

  await expectNoHorizontalPageScroll(page);
  await saveScreenshot(page, 'phone');
});
