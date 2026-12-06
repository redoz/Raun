// What a run reports beside its scenarios: a fault outside every step, and scenarios it never started.
// Either one makes the run a failed run, even when every scenario in the report passed.
import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures.ts';
import type { ReportModel } from '../support/report-model.ts';

const problems = (page: Page) => page.getByRole('alert');
const runStatus = (page: Page) => page.locator('[data-run-status]');

/** The sample's passed scenarios only, so nothing but the run itself can make the run fail. */
const allPassed = (sample: ReportModel): ReportModel => {
  const scenarios = sample.scenarios.filter((scenario) => scenario.status === 'passed');
  return { ...sample, scenarios, summary: { ...sample.summary, passed: scenarios.length, failed: 0, skipped: 0 } };
};

test('a run without problems shows no banner and passes', async ({ openReport, sample, page }) => {
  await openReport({ model: allPassed(sample) });

  await expect(problems(page)).toHaveCount(0);
  await expect(runStatus(page)).toHaveAttribute('data-run-status', 'pass');
});

test('every fault outside the steps gets a banner and fails the run', async ({ openReport, sample, page }) => {
  const faults = ["Scenario 'booking' failed outside its steps: <dispose failed>", 'the second fault'];
  await openReport({ model: { ...allPassed(sample), faults } });

  await expect(problems(page)).toHaveText(faults);
  await expect(problems(page).first()).toBeVisible();
  await expect(runStatus(page)).toHaveAttribute('data-run-status', 'fail');
});

test('scenarios the run never started are counted in a banner and fail the run', async ({
  openReport,
  sample,
  page,
}) => {
  const notRun = '3 of 8 scenarios did not run: the run was cancelled.';
  await openReport({ model: { ...allPassed(sample), notRun } });

  await expect(problems(page)).toHaveText([notRun]);
  await expect(problems(page)).toBeVisible();
  await expect(runStatus(page)).toHaveAttribute('data-run-status', 'fail');
});
