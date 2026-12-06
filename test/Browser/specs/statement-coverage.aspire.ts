import { type Page } from '@playwright/test';
import { test, expect } from '../support/fixtures.ts';
import type { ReportCoverageSource } from '../support/report-model.ts';

const dialog = (page: Page) => page.getByRole('dialog', { name: 'Statement coverage' });
const picker = (page: Page) => page.getByLabel('Source file', { exact: true });

async function expand(page: Page, name: string) {
  const row = page.locator('.coverage-row').filter({ has: page.getByText(name, { exact: true }) });
  await row.locator('.coverage-toggle').click();
}

async function openApi(page: Page, classified: boolean, method: 'Book' | 'List') {
  await page.locator('#report-tab-coverage').click();
  if (!classified) {
    const option = picker(page)
      .locator('option')
      .filter({ hasText: /^AspireAppointments.Api · .*Program\.cs$/ });
    await picker(page).selectOption({ label: await option.innerText() });
    return;
  }
  for (const name of ['AspireAppointments.Api', '(global namespace)', 'Schedule']) await expand(page, name);
  await page
    .locator('.coverage-row-name')
    .filter({ hasText: new RegExp(`^${method}\\(`) })
    .click();
}

async function inspect(page: Page, fragment: string, token: string) {
  await page.keyboard.press('Escape');
  const line = page.locator('.coverage-source-line').filter({ hasText: fragment }).first();
  await line.locator('[data-statement-hit]').filter({ hasText: token }).first().click();
  return dialog(page);
}

test('service hits belong to the scenarios and steps which sent the request', async ({ openReport, sample, page }) => {
  await openReport();
  await openApi(page, Boolean(sample.coverage), 'Book');
  const shared = await inspect(page, 'RoleOf(http) is not "admin"', 'RoleOf');
  await expect(shared).toContainText('an admin books an appointment a patient can read');
  await expect(shared).toContainText('a patient may not book appointments');
  await expect(shared).toContainText('the same booking is accepted for an admin and rejected for a patient');
  const denied = await inspect(page, 'return Results.StatusCode(StatusCodes.Status403Forbidden)', 'return');
  await expect(denied).not.toContainText('an admin books an appointment a patient can read');
  await expect(denied).not.toContainText('When an admin books');
  const patient = denied.getByRole('link', { name: 'a patient may not book appointments', exact: true });
  const owner = denied
    .locator('section')
    .filter({ has: page.getByRole('link', { name: 'a patient may not book appointments', exact: true }) });
  await expect(owner.locator('.statement-scenario .scenario-status')).toHaveAttribute('aria-label', 'passed');
  const step = owner.locator('.statement-step').filter({ hasText: 'When a patient tries to book' });
  await expect(step.locator('.scenario-status')).toHaveAttribute('aria-label', 'passed');
  expect(await owner.locator('.statement-gap').count()).toBeGreaterThanOrEqual(2);
  await patient.click();
  await expect(page.locator('.card:target:not(.collapsed)')).toContainText('a patient may not book appointments');
});

test('service statement probes distinguish the two List arms', async ({ openReport, sample, page }) => {
  await openReport();
  await openApi(page, Boolean(sample.coverage), 'List');
  const declaration = page.locator('.coverage-source-line').filter({ hasText: 'public IResult List(' });
  const line = Number(await declaration.getAttribute('data-source-line'));
  await page
    .locator(`[data-source-line="${line + 1}"] [data-statement-hit]`)
    .first()
    .click();
  await expect(dialog(page)).toContainText('No recorded hits');
  await page.keyboard.press('Escape');
  await page
    .locator(`[data-source-line="${line + 2}"] [data-statement-hit]`)
    .first()
    .click();
  await expect(dialog(page)).toContainText('an admin clears the schedule');
});

function guards(source: ReportCoverageSource) {
  return source.branches.filter(
    (b) => source.text.slice(b.start, b.start + b.length) === 'ArgumentNullException.ThrowIfNull(context)',
  );
}

// The project report includes collector evidence in addition to the statement payload.
test('classified paths: guard and throwing ternary judgments use direct path evidence', ({ sample }) => {
  const methods = sample.coverage?.types.flatMap((type) => type.methods) ?? [];
  const guard = methods
    .flatMap((m) => m.sources)
    .filter((s) => s.path.endsWith('AppointmentsDsl.cs'))
    .flatMap(guards);
  expect(guard).toHaveLength(1);
  expect(guard[0]).toMatchObject({ outcome: 'partial', reason: 'helper-returned' });
  const rejected = methods.find((m) => m.signature.includes('AttemptWasRejected('));
  const decision = rejected?.sources
    .flatMap((s) => s.branches)
    .find((b) => b.parts.some((p) => p.label === 'False arm'));
  expect(decision?.parts.map((p) => p.judgment)).toEqual(['True only', 'Taken', 'Not taken']);
});

test('classified paths: the assembly picker opens the file review and hover offers counts before details', async ({
  page,
  openReport,
}) => {
  await openReport();
  const assemblies = page.locator('.coverage-collection');
  const button = assemblies.getByRole('button', { name: /Assemblies covered/ });
  await button.click();
  await page.getByText('Wall clock', { exact: true }).click();
  await expect(assemblies.locator('.coverage-notes')).toBeHidden();
  await button.click();
  for (const group of ['Roots', 'Included', 'Excluded']) {
    const rows = assemblies
      .locator('section')
      .filter({ has: page.getByRole('heading', { name: group, exact: true }) })
      .locator('li');
    expect(await rows.count()).toBeGreaterThan(0);
    await expect(rows.locator('.coverage-framework')).toHaveCount(await rows.count());
  }
  await assemblies.getByRole('link', { name: 'AspireAppointments.Api', exact: true }).click();
  await expect(page.locator('.coverage-row[aria-selected="true"] .coverage-row-name')).toHaveText(
    'AspireAppointments.Api',
  );
  const files = page.locator('.coverage-review-file');
  await expectUniqueFileLines(page);
  await files.first().locator('summary').click();
  await expect(files.first().locator('.coverage-source')).toBeHidden();
  await files.first().locator('summary').click();
  await files.locator('[data-statement-hit]').filter({ hasText: 'RoleOf' }).first().hover();
  const count = page.getByRole('button', { name: /at least \d+ execution/i });
  await expect(count).toBeVisible();
  await expect(dialog(page)).toBeHidden();
  await count.click();
  await expect(dialog(page)).toContainText('an admin books an appointment');
});

test('startup code can run without a matching scenario span', async ({ page, openReport, sample }) => {
  await openReport();
  await openStartup(page, Boolean(sample.coverage));
  const startup = await inspect(page, 'var app = builder.Build();', 'builder.Build');
  await expect(startup).toContainText('no matching scenario span');
  await expect(startup).not.toContainText('0 scenarios');
});

async function openStartup(page: Page, classified: boolean) {
  if (!classified) {
    await openApi(page, false, 'Book');
    return;
  }
  await page.locator('#report-tab-coverage').click();
  for (const name of ['AspireAppointments.Api', '(global namespace)', 'Program']) await expand(page, name);
  await page.getByText('Top-level code', { exact: true }).click();
}

test('classified paths: startup marks the one-sided decision on its condition line', async ({ openReport, page }) => {
  await openReport();
  await openStartup(page, true);
  const fragment = 'if (builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]';
  const line = page.locator('.coverage-source-line').filter({ hasText: fragment });
  await expect(line.locator('[data-partial-range]')).toBeVisible();
  const startup = await inspect(page, fragment, 'builder');
  await expect(startup).toContainText(/condition was only observed to be (true|false) in this run/);
  await expect(startup).toContainText('no matching scenario span');
});

test('classified paths: deferred tracing configuration does not determine the selected arm', async ({
  page,
  openReport,
}) => {
  await openReport();
  await page.locator('#report-tab-coverage').click();
  for (const name of ['AspireAppointments.Tests', '(global namespace)', 'Program']) await expand(page, name);
  await page.getByText('Top-level code', { exact: true }).click();
  const source = page.locator('.coverage-source-code').filter({ hasText: 'using var tracing' });
  await source
    .locator('[data-coverage-part="Condition"]')
    .filter({ hasText: 'Environment.GetEnvironmentVariable' })
    .first()
    .click();
  await expect(dialog(page)).not.toContainText('No recorded hits');
  const judgments = [];
  for (const arm of ['True arm', 'False arm']) {
    await page.keyboard.press('Escape');
    await source.locator(`[data-coverage-part="${arm}"]`).first().click();
    judgments.push(await dialog(page).locator('.statement-grade').innerText());
    await expect(source.locator(`[data-coverage-part="${arm}"].coverage-path-active`).first()).toBeVisible();
    await expect(source.locator('.coverage-path-active').filter({ hasText: 'resource.AddService' })).toHaveCount(0);
  }
  expect(judgments.sort()).toEqual(['Not taken', 'Taken']);
});

async function expectUniqueFileLines(page: Page) {
  const files = page.locator('.coverage-review-file');
  expect(await files.count()).toBeGreaterThan(0);
  for (const file of await files.all()) {
    await expect(file.locator('summary')).toHaveText(/^AspireAppointments.Api · /);
    const lines = await file
      .locator('[data-source-line]')
      .evaluateAll((nodes) => nodes.map((n) => n.getAttribute('data-source-line')));
    expect(new Set(lines).size).toBe(lines.length);
  }
}
