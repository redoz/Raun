// Classified coverage of the Aspire sample: the API runs in a process of its own, and the Microsoft
// collector follows it there.
import { type Page } from '@playwright/test';
import { test, expect } from '../support/fixtures.ts';
import type { ReportCoverageBranch, ReportModel } from '../support/report-model.ts';

/** The API's branches, by the method they are in. */
function apiBranches(report: ReportModel, method: string): ReportCoverageBranch[] {
  const types = (report.coverage?.types ?? []).filter((type) => type.assembly === 'AspireAppointments.Api');
  return types
    .flatMap((type) => type.methods)
    .filter((candidate) => candidate.signature.includes(`.${method}(`))
    .flatMap((candidate) => candidate.sources)
    .flatMap((source) => source.branches);
}

test('a check in the API is covered when both outcomes ran and partly covered when one did', ({ sample }) => {
  // Admins and patients both try to book. Only an admin clears the schedule.
  expect(apiBranches(sample, 'Book').map((branch) => branch.outcome)).toEqual(['covered']);
  const [clear, ...others] = apiBranches(sample, 'Clear');
  expect(others).toEqual([]);
  expect(clear).toMatchObject({ outcome: 'partial', reason: 'condition-false' });
  expect(clear.parts.map((part) => `${part.label}: ${part.judgment}`)).toEqual([
    'Condition: False only',
    'If body: Not taken',
  ]);
});

test('a conditional expression in the API is partly covered when one arm never ran', ({ sample }) => {
  // Nobody lists the schedule without a role. Get makes two decisions in one statement, which cannot be told apart.
  expect(apiBranches(sample, 'List').map((branch) => branch.outcome)).toEqual(['partial']);
  expect(apiBranches(sample, 'Get').map((branch) => branch.reason)).toEqual(['shared-range', 'shared-range']);
});

test('the assembly picker opens the file review of the API', async ({ page, openReport }) => {
  await openReport();
  const assemblies = page.locator('.coverage-collection');
  const button = assemblies.getByRole('button', { name: /Assemblies covered/ });
  await button.click();
  await page.getByText('Wall clock', { exact: true }).click();
  await expect(assemblies.locator('.coverage-notes')).toBeHidden();
  await button.click();
  for (const group of ['Roots', 'Included', 'Excluded']) await expectFrameworks(page, group);
  await assemblies.getByRole('link', { name: 'AspireAppointments.Api', exact: true }).click();
  await expect(page.locator('.coverage-row[aria-selected="true"] .coverage-row-name')).toHaveText(
    'AspireAppointments.Api',
  );
  await expectUniqueFileLines(page);
  const file = page.locator('.coverage-review-file').first();
  await file.locator('summary').click();
  await expect(file.locator('.coverage-source')).toBeHidden();
});

test('pointing at measured code offers its count, and the details explain the branch', async ({ page, openReport }) => {
  await openReport({ query: '#coverage/assembly/AspireAppointments.Api' });
  const line = page.locator('.coverage-source-line').filter({ hasText: 'RoleOf(http) is not "admin"' }).last();
  await line.locator('[data-coverage-part="Condition"]').first().hover();
  const count = page.getByRole('button', { name: /at least 1 execution/i });
  await expect(count).toBeVisible();
  const details = page.getByRole('dialog', { name: 'Coverage details' });
  await expect(details).toBeHidden();
  await count.click();
  await expect(details).toContainText('Executed');
  await expect(details).toContainText('False only');
  await expect(details).toContainText('The condition was only observed to be false in this run.');
});

async function expectFrameworks(page: Page, group: string) {
  const rows = page
    .locator('.coverage-collection section')
    .filter({ has: page.getByRole('heading', { name: group, exact: true }) })
    .locator('li');
  expect(await rows.count()).toBeGreaterThan(0);
  await expect(rows.locator('.coverage-framework')).toHaveCount(await rows.count());
}

async function expectUniqueFileLines(page: Page) {
  const files = page.locator('.coverage-review-file');
  expect(await files.count()).toBeGreaterThan(0);
  for (const file of await files.all()) {
    await expect(file.locator('summary')).toHaveText(/^AspireAppointments.Api /);
    const lines = await file
      .locator('[data-source-line]')
      .evaluateAll((nodes) => nodes.map((n) => n.getAttribute('data-source-line')));
    expect(new Set(lines).size).toBe(lines.length);
  }
}
