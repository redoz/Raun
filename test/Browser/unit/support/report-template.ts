// Runs parts of the real report template's JavaScript in node:vm, against the fake DOM.
//
// The report is one HTML file (src/Raun/Reporting/Html/report-template.html) whose single inline
// <script> does everything. A unit test picks the functions it needs by naming text markers in that
// script: a slice starts at the first occurrence of `from` and ends just before the first `to` that
// follows it. The slices run, in the order given, as separate scripts in ONE fresh vm context whose
// global object holds only the `globals` the test passes. So a test states exactly which template
// code it trusts and which browser and report pieces it replaces with stand-ins.
//
// The template's script is plain, untyped JavaScript. Each test file declares an interface for the
// functions and constants it uses from its slices (their parameters and results as the template
// uses them) and treats the context loadTemplateSlices returns as that interface. Nothing checks the
// interface against the template: a function that is missing or renamed fails when a test calls it.
//
// RAUN_REPORT_TEMPLATE points the tests at another template (the browser tests honour the same
// variable), for example a deliberately broken copy to confirm that a check can fail.
import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';

const repositoryRoot = path.resolve(import.meta.dirname, '../../../..');
export const templatePath = path.resolve(
  process.env.RAUN_REPORT_TEMPLATE ?? path.join(repositoryRoot, 'src/Raun/Reporting/Html/report-template.html'),
);

/** The template text, read once per test file. */
export const template = fs.readFileSync(templatePath, 'utf8');

/** A piece of the template's script: from the first `from` up to, not including, the next `to`. */
export interface TemplateSlice {
  from: string;
  to: string;
}

function indexOfMarker(marker: string, from = 0): number {
  const index = template.indexOf(marker, from);
  if (index < 0) throw new Error(`The report template (${templatePath}) no longer contains ${JSON.stringify(marker)}.`);
  return index;
}

/** The template text from the first `from` up to, not including, the first `to` after it. */
function sliceTemplate({ from, to }: TemplateSlice): string {
  const start = indexOfMarker(from);
  return template.slice(start, indexOfMarker(to, start + from.length));
}

export interface LoadOptions {
  /** The whole global scope the template code sees (document, el, ...). */
  globals: object;
  /** The template code to run, in order. */
  slices: TemplateSlice[];
  /** Top-level constants to copy onto `context.exposed`. */
  expose?: string[];
}

/**
 * Creates a vm context from `globals`, runs each slice in it in order, and returns the context.
 *
 * Function declarations in a slice become properties of the returned context, so a test calls them
 * as `context.messageHtml(...)`. Top-level `const`/`let` bindings do not; name the ones a test needs
 * in `expose` and they are copied onto `context.exposed` after the slices have run.
 */
export function loadTemplateSlices({ globals, slices, expose = [] }: LoadOptions): vm.Context {
  const context = vm.createContext({ ...globals });
  for (const slice of slices) vm.runInContext(sliceTemplate(slice), context);
  if (expose.length > 0) vm.runInContext(`this.exposed = { ${expose.join(', ')} };`, context);
  return context;
}

/**
 * Runs the template's entire inline <script>, exactly as a browser would on page load, and returns
 * the context. `globals.document` must already hold the elements the script looks up by id
 * (`model`, `report`, `run-summary`).
 */
export function runWholeReportScript(globals: object): vm.Context {
  const opening = '  <script>';
  const code = template.slice(indexOfMarker(opening) + opening.length, template.lastIndexOf('  </script>'));
  const context = vm.createContext({ ...globals });
  vm.runInContext(code, context);
  return context;
}

/** Evaluates `code` in a context the report script ran in; the result is whatever the script returns. */
export function evaluateIn(context: vm.Context, code: string): unknown {
  const result: unknown = vm.runInContext(code, context);
  return result;
}
