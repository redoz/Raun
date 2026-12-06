// The report template and the files its script is made of, as Raun joins them.
//
// src/Raun/Reporting/Html/report-template.html lists its script files, one `/*__RAUN_SCRIPT__ name.js */`
// line each; a report has the files' text in place of those lines. HtmlReportTemplate.cs does the
// same when Raun writes a report.
//
// RAUN_REPORT_TEMPLATE points every test at another template, to confirm that a check can fail. A
// script file is read from the `script` folder next to that template, or else from src/. So a broken
// copy needs only the template and the one file that is broken; see README.md.
import fs from 'node:fs';
import path from 'node:path';

export const repositoryRoot = path.resolve(import.meta.dirname, '../../..');

const sourceFolder = path.join(repositoryRoot, 'src/Raun/Reporting/Html');
export const templatePath = path.resolve(
  process.env.RAUN_REPORT_TEMPLATE ?? path.join(sourceFolder, 'report-template.html'),
);

const SCRIPT_FILE_LINE = /^ *\/\*__RAUN_SCRIPT__ ([\w-]+\.js) \*\/\n/gm;

/** A text file with LF line endings: a browser reads CRLF as LF before it hashes a script. */
const readText = (file: string): string => fs.readFileSync(file, 'utf8').replaceAll('\r\n', '\n');

/** One file of the report's script; `template` says which template it belongs to. */
export function readScriptFile(name: string, template: string = templatePath): string {
  const beside = path.join(path.dirname(template), 'script', name);
  return readText(fs.existsSync(beside) ? beside : path.join(sourceFolder, 'script', name));
}

/** The names of the report's script files, in the order the template joins them. */
export function scriptFiles(template: string = templatePath): string[] {
  return [...readText(template).matchAll(SCRIPT_FILE_LINE)].map(([, name = '']) => name);
}

/** The template with its script files in place. */
export function joinTemplate(template: string = templatePath): string {
  return readText(template).replace(SCRIPT_FILE_LINE, (_line, name: string) => readScriptFile(name, template));
}
