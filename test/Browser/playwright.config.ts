// Browser tests for the HTML report.
//
// Every test renders the report template from this checkout (src/Raun/Reporting/Html) with the
// model taken from a real AppointmentTests report, then drives it in headless Chromium.
// Produce that report first and point RAUN_SAMPLE_REPORT at it; see README.md.
import path from 'node:path';
import { defineConfig } from '@playwright/test';

const repositoryRoot = path.resolve(import.meta.dirname, '../..');

export default defineConfig({
  testDir: 'specs',
  testMatch: process.env.RAUN_ASPIRE_REPORT ? '*.aspire.ts' : '*.spec.ts',
  // Screenshots, traces and the rendered fixture pages of each test land here.
  outputDir: path.join(repositoryRoot, 'artifacts/browser-tests'),

  // A failing check fails the run. Nothing is retried, so a flaky check shows up as a failure.
  retries: 0,
  forbidOnly: Boolean(process.env.CI),
  fullyParallel: true,
  reporter: [
    ['list'],
    ['html', { open: 'never', outputFolder: path.join(repositoryRoot, 'artifacts/browser-report') }],
  ],

  use: {
    browserName: 'chromium',
    headless: true,
    viewport: { width: 1440, height: 900 },
    trace: 'retain-on-failure',
    launchOptions: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE
      ? { executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE }
      : {},
  },
});
