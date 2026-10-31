// Reads the sample report and writes report pages from the current template.
//
// The browser tests never run Raun themselves. A report produced by the AppointmentTests sample
// (RAUN_SAMPLE_REPORT) supplies real data; its model JSON is poured into the report template in
// this checkout. So the tests always check the template as it is now, against real results.
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');

const repositoryRoot = path.resolve(__dirname, '../../..');
// RAUN_REPORT_TEMPLATE points the tests at another template, for example a deliberately broken
// copy to confirm that a check can fail. Unset, the tests use the template in src/.
const templatePath = path.resolve(
  process.env.RAUN_REPORT_TEMPLATE ?? path.join(repositoryRoot, 'src/Raun/Reporting/Html/report-template.html'),
);

// The report template carries this marker where the model JSON goes.
const MODEL_PLACEHOLDER = '/*__RAUN_REPORT_JSON__*/';
// A produced report carries its model in this element.
const MODEL_ELEMENT = /<script id="model" type="application\/json">([\s\S]*?)<\/script>/;

function sampleReportPath() {
  const reportPath = process.env.RAUN_SAMPLE_REPORT;
  if (!reportPath) {
    throw new Error(
      'Set RAUN_SAMPLE_REPORT to the raun-report.html that the AppointmentTests sample produced (see test/Browser/README.md).',
    );
  }
  return path.resolve(reportPath);
}

/** The report model of a produced report, parsed from its embedded JSON. */
function readModel(reportPath) {
  const html = fs.readFileSync(reportPath, 'utf8');
  const match = html.match(MODEL_ELEMENT);
  if (!match) throw new Error(`${reportPath} has no <script id="model"> element; is it a Raun report?`);
  return JSON.parse(match[1]);
}

function readTemplate(file = templatePath) {
  return fs.readFileSync(file, 'utf8');
}

/**
 * Writes `model` into the report template as `file` and returns the file's URL.
 * `<` is escaped as < so that no string in the model can close the script element.
 */
function writeReport(file, model, template = readTemplate()) {
  const json = JSON.stringify(model).replaceAll('<', '\\u003C');
  fs.mkdirSync(path.dirname(file), { recursive: true });
  // A replacer function, so `$` sequences in the JSON are not read as replacement patterns.
  fs.writeFileSync(
    file,
    template.replace(MODEL_PLACEHOLDER, () => json),
  );
  return pathToFileURL(file).href;
}

module.exports = { repositoryRoot, templatePath, sampleReportPath, readModel, readTemplate, writeReport };
