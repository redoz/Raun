// Runs parts of the real report template's JavaScript in node:vm, against the fake DOM.
//
// The report is one HTML file (src/Raun/Reporting/Html/report-template.html) whose single inline
// <script> does everything. A unit test picks the functions it needs by naming text markers in that
// script: a slice starts at the first occurrence of `from` and ends just before the first `to` that
// follows it. The slices run, in the order given, as separate scripts in ONE fresh vm context whose
// global object holds only the `globals` the test passes. So a test states exactly which template
// code it trusts and which browser and report pieces it replaces with stand-ins.
//
// RAUN_REPORT_TEMPLATE points the tests at another template (the browser tests honour the same
// variable), for example a deliberately broken copy to confirm that a check can fail.
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const repositoryRoot = path.resolve(__dirname, '../../../..');
const templatePath = path.resolve(
  process.env.RAUN_REPORT_TEMPLATE ?? path.join(repositoryRoot, 'src/Raun/Reporting/Html/report-template.html'),
);

/** The template text, read once per test file. */
const template = fs.readFileSync(templatePath, 'utf8');

function indexOfMarker(marker, from = 0) {
  const index = template.indexOf(marker, from);
  if (index < 0) throw new Error(`The report template (${templatePath}) no longer contains ${JSON.stringify(marker)}.`);
  return index;
}

/** The template text from the first `from` up to, not including, the first `to` after it. */
function sliceTemplate({ from, to }) {
  const start = indexOfMarker(from);
  return template.slice(start, indexOfMarker(to, start + from.length));
}

/**
 * Creates a vm context from `globals`, runs each slice in it in order, and returns the context.
 *
 * Function declarations in a slice become properties of the returned context, so a test calls them
 * as `context.messageHtml(...)`. Top-level `const`/`let` bindings do not; name the ones a test needs
 * in `expose` and they are copied onto `context.exposed` after the slices have run.
 *
 * @param {object} options
 * @param {object} options.globals  the whole global scope the template code sees (document, el, ...)
 * @param {{from: string, to: string}[]} options.slices  the template code to run, in order
 * @param {string[]} [options.expose]  top-level constants to copy onto `context.exposed`
 */
function loadTemplateSlices({ globals, slices, expose = [] }) {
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
function runWholeReportScript(globals) {
  const opening = '  <script>';
  const code = template.slice(indexOfMarker(opening) + opening.length, template.lastIndexOf('  </script>'));
  const context = vm.createContext({ ...globals });
  vm.runInContext(code, context);
  return context;
}

module.exports = { template, templatePath, loadTemplateSlices, runWholeReportScript };
