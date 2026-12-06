// Runs the report's own JavaScript (src/Raun/Reporting/Html/script) in node:vm, against the fake DOM.
//
// The files share one scope, as they do in a report, where they are one script. All but start.js only
// declare functions and constants, so a test can load those and call what it needs with a page of its
// own. The `globals` a test passes are the whole browser the code sees.
//
// The report's script is plain, untyped JavaScript. Each test file declares an interface for the
// functions and constants it uses (their parameters and results as the script uses them) and treats
// the context loadReportScript returns as that interface. Nothing checks the interface against the
// script: a function that is missing or renamed fails when a test calls it.
//
// RAUN_REPORT_TEMPLATE points the tests at another template and its files (support/report-template.ts).
import vm from 'node:vm';
import { joinTemplate, readScriptFile, scriptFiles } from '../../support/report-template.ts';

/** The template text with its script in place, read once per test file. */
export const template = joinTemplate();

/** The file that builds the page; every other file only declares. */
const START = 'start.js';

function run(names: string[], globals: object): vm.Context {
  const context = vm.createContext({ ...globals });
  for (const name of names) vm.runInContext('"use strict";' + readScriptFile(name), context, { filename: name });
  return context;
}

export interface LoadOptions {
  /** The whole browser the script sees (document, Blob, ...). */
  globals: object;
  /** Top-level constants to copy onto `context.exposed`. */
  expose?: string[];
}

/**
 * Loads every file but start.js and returns the context. Functions are properties of it, so a test
 * calls them as `context.messageHtml(...)`. Constants are not; name the ones a test needs in `expose`.
 */
export function loadReportScript({ globals, expose = [] }: LoadOptions): vm.Context {
  const context = run(
    scriptFiles().filter((name) => name !== START),
    globals,
  );
  if (expose.length > 0) vm.runInContext(`this.exposed = { ${expose.join(', ')} };`, context);
  return context;
}

/**
 * Runs the whole script, as a browser does when it opens a report, and returns the context.
 * `globals.document` must already hold the elements the script looks up by id (`model`, `report`,
 * `run-summary`).
 */
export function runWholeReportScript(globals: object): vm.Context {
  return run(scriptFiles(), globals);
}

/** Evaluates `code` in a context the report script ran in; the result is whatever the script returns. */
export function evaluateIn(context: vm.Context, code: string): unknown {
  const result: unknown = vm.runInContext(code, context);
  return result;
}
