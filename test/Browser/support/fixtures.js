// The `test` every spec uses: Playwright's own, plus what a report test needs.
//
//   sample       A fresh copy of the sample report's model. Change it freely; no other test sees it.
//   openReport   Writes a report page from a model and opens it. Returns a ReportPage.
//   (automatic)  Any uncaught error in the page fails the test after it has run.
const { test: base, expect } = require('@playwright/test');
const { sampleReportPath, readModel, writeReport } = require('./report-file');
const { ReportPage } = require('./report-page');

const test = base.extend({
  // Parsed once per worker; each test gets its own copy.
  sampleModel: [
    // eslint-disable-next-line no-empty-pattern -- Playwright requires the fixtures object here.
    async ({}, use) => {
      await use(readModel(sampleReportPath()));
    },
    { scope: 'worker' },
  ],

  sample: async ({ sampleModel }, use) => {
    await use(structuredClone(sampleModel));
  },

  /**
   * openReport({ model, name, query }) writes `model` (default: the sample) to `<name>.html` in the
   * test's output directory, opens it with `query` appended (for example '?tag=area:users'),
   * and waits for web fonts so that measurements are stable.
   */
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
      const errors = [];
      page.on('pageerror', (error) => errors.push(error.message));
      await use();
      expect(errors, 'uncaught errors in the report page').toEqual([]);
    },
    { auto: true },
  ],
});

/** Saves a screenshot of the page to the test's output directory, for people to look at. */
async function saveScreenshot(page, name) {
  await page.screenshot({ path: test.info().outputPath(`${name}.png`) });
}

module.exports = { test, expect, saveScreenshot };
