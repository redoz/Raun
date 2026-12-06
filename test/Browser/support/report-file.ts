// Reads the sample report and writes report pages from the current template.
//
// The browser tests never run Raun themselves. A report produced by the AppointmentTests sample
// (RAUN_SAMPLE_REPORT) supplies real data; its model JSON is poured into the report template in
// this checkout. So the tests always check the template as it is now, against real results.
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import type { ReportModel } from './report-model.ts';

export const repositoryRoot = path.resolve(import.meta.dirname, '../../..');

// RAUN_REPORT_TEMPLATE points the tests at another template, for example a deliberately broken
// copy to confirm that a check can fail. Unset, the tests use the template in src/.
const templatePath = path.resolve(
  process.env.RAUN_REPORT_TEMPLATE ?? path.join(repositoryRoot, 'src/Raun/Reporting/Html/report-template.html'),
);

// The report template carries this marker where the model JSON goes.
const MODEL_PLACEHOLDER = '/*__RAUN_REPORT_JSON__*/';
// A produced report carries its model in this element.
const MODEL_ELEMENT = /<script id="model" type="application\/json">([\s\S]*?)<\/script>/;

export function sampleReportPath(): string {
  const reportPath = process.env.RAUN_ASPIRE_REPORT ?? process.env.RAUN_SAMPLE_REPORT;
  if (!reportPath) {
    throw new Error(
      'Set RAUN_SAMPLE_REPORT to the HTML report that the AppointmentTests sample wrote, AppointmentTests_net10.0.html (see test/Browser/README.md).',
    );
  }
  return path.resolve(reportPath);
}

/**
 * The report model of a produced report, parsed from its embedded JSON. The JSON is trusted to
 * have the ReportModel shape; specs/report-model.spec.ts checks that against the sample.
 */
export function readModel(reportPath: string): ReportModel {
  const html = fs.readFileSync(reportPath, 'utf8');
  const json = MODEL_ELEMENT.exec(html)?.[1];
  if (json === undefined) throw new Error(`${reportPath} has no <script id="model"> element; is it a Raun report?`);
  return JSON.parse(json) as ReportModel;
}

export function readTemplate(file: string = templatePath): string {
  return fs.readFileSync(file, 'utf8');
}

/**
 * Writes `model` into the report template as `file` and returns the file's URL.
 * Every `<` is written as the JSON escape <, so no string in the model can close the script element.
 */
export function writeReport(file: string, model: ReportModel, template: string = readTemplate()): string {
  const json = JSON.stringify(model).replaceAll('<', '\\u003C');
  fs.mkdirSync(path.dirname(file), { recursive: true });
  // A replacer function, so `$` sequences in the JSON are not read as replacement patterns.
  fs.writeFileSync(
    file,
    template.replace(MODEL_PLACEHOLDER, () => json),
  );
  return pathToFileURL(file).href;
}
