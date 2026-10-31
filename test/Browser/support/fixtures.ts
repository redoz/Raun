// The `test` every spec uses: Playwright's own, plus what a report test needs.
//
//   sample       A fresh copy of the sample report's model. Change it freely; no other test sees it.
//   openReport   Writes a report page from a model and opens it. Returns a ReportPage.
//   (automatic)  Any uncaught error in the page fails the test after it has run.
import { test as base, expect, type Page } from '@playwright/test';
import { sampleReportPath, readModel, writeReport } from './report-file.ts';
import { ReportPage } from './report-page.ts';
import type { ReportModel } from './report-model.ts';

export interface OpenReportOptions {
  /** The model to render; default: the test's copy of the sample. */
  model?: ReportModel;
  /** File name (without .html) in the test's output directory; default: report. */
  name?: string;
  /** Appended to the page URL, for example '?tag=area:users'. */
  query?: string;
}

/** The openReport fixture: writes a report page from a model and opens it. */
export type OpenReport = (options?: OpenReportOptions) => Promise<ReportPage>;

interface ReportFixtures {
  sample: ReportModel;
  openReport: OpenReport;
  failOnPageErrors: undefined;
}

interface ReportWorkerFixtures {
  sampleModel: ReportModel;
}

export const test = base.extend<ReportFixtures, ReportWorkerFixtures>({
  // Parsed once per worker; each test gets its own copy.
  sampleModel: [
    // Playwright requires the fixtures object as the first parameter, even when it is empty.
    async ({}, use) => {
      await use(readModel(sampleReportPath()));
    },
    { scope: 'worker' },
  ],

  sample: async ({ sampleModel }, use) => {
    await use(structuredClone(sampleModel));
  },

  // Writes the model, opens the page, and waits for web fonts so that measurements are stable.
  openReport: async ({ page, sample }, use, testInfo) => {
    await use(async ({ model = sample, name = 'report', query = '' } = {}) => {
      const url = writeReport(testInfo.outputPath(`${name}.html`), model);
      await page.goto(url + query);
      await page.evaluate(() => document.fonts.ready);
      return new ReportPage(page, url);
    });
  },

  failOnPageErrors: [
    async ({ page }, use) => {
      const errors: string[] = [];
      page.on('pageerror', (error) => errors.push(error.message));
      await use(undefined);
      expect(errors, 'uncaught errors in the report page').toEqual([]);
    },
    { auto: true },
  ],
});

export { expect };

/** Saves a screenshot of the page to the test's output directory, for people to look at. */
export async function saveScreenshot(page: Page, name: string): Promise<void> {
  await page.screenshot({ path: test.info().outputPath(`${name}.png`) });
}
