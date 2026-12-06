// A report shows text it does not control (logs, keys, attachments) and is opened from CI artifacts.
// Escaping keeps that text inert; the page's Content-Security-Policy is the second line: only the
// report's own script runs, and nothing is loaded from anywhere.
import fs from 'node:fs';
import { pathToFileURL } from 'node:url';
import type { Page } from '@playwright/test';
import { test, expect } from '../support/fixtures.ts';
import { readTemplate, sampleReportPath, writeReport } from '../support/report-file.ts';

/** Counts what the page's policy blocked, by directive, from before the page's first script. */
async function recordViolations(page: Page): Promise<() => Promise<string[]>> {
  await page.addInitScript(() => {
    const blocked: string[] = [];
    Object.assign(window, { blocked });
    document.addEventListener('securitypolicyviolation', (event) => blocked.push(event.effectiveDirective));
  });
  return () => page.evaluate(() => (window as unknown as { blocked: string[] }).blocked);
}

/** What injected code would have set. */
const injectedRan = (page: Page): Promise<boolean> => page.evaluate(() => 'injected' in window);

test('a script injected into the page is blocked, and the report still renders', async ({ page, sample }, testInfo) => {
  const violations = await recordViolations(page);
  const template = readTemplate().replace('<main ', () => '<script id="evil">window.injected = true</script><main ');
  await page.goto(writeReport(testInfo.outputPath('injected.html'), sample, template));
  await expect(page.locator('.card').first()).toBeVisible();
  expect(await injectedRan(page), 'the injected script ran').toBe(false);
  expect(await violations()).toEqual(['script-src-elem']);
});

test('markup injected while the report is open runs no handler and loads nothing', async ({ openReport, page }) => {
  const violations = await recordViolations(page);
  await openReport();
  await page.evaluate(() => {
    const host = document.createElement('div');
    host.innerHTML = '<img src="https://example.invalid/x.png" onerror="window.injected = true">';
    document.body.append(host);
  });
  await expect.poll(async () => (await violations()).sort()).toEqual(['img-src', 'script-src-attr']);
  expect(await injectedRan(page), 'the injected handler ran').toBe(false);
});

test('the policy blocks nothing the report itself needs', async ({ openReport, page }) => {
  const violations = await recordViolations(page);
  await openReport();
  await page.locator('.card-head').first().click();
  await expect(page.locator('.card').first().locator('.step-entry').first()).toBeVisible();
  await page.locator('[data-view="coverage"]').click();
  await expect(page.locator('.coverage-findings')).toBeVisible();
  expect(await violations()).toEqual([]);
});

test('a report as Raun wrote it runs its script', async ({ page }) => {
  // Not the template in this checkout: the file the sample run produced, with the hash C# computed.
  const produced = sampleReportPath();
  expect(fs.readFileSync(produced, 'utf8')).toContain("script-src 'sha256-");
  await page.goto(pathToFileURL(produced).href);
  await expect(page.locator('.card').first()).toBeVisible();
});
