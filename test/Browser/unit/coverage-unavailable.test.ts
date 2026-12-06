// Unit tests for the Coverage tab of a run that has no branch coverage to show.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { FakeDocument, el, svgEl, textOf, type FakeElement } from './support/fake-dom.ts';
import { loadTemplateSlices } from './support/report-template.ts';
import type { ReportCoverage } from '../support/report-model.ts';

/** What this test uses from the slice (see support/report-template.ts). */
interface CoverageScript {
  buildCoverageReport(coverage: ReportCoverage): FakeElement;
}

const reportScript = loadTemplateSlices({
  globals: { document: new FakeDocument(), el, svgEl },
  slices: [{ from: 'function stepNotesHtml', to: 'function renderAll' }],
}) as CoverageScript;

const unavailable: ReportCoverage = {
  status: 'unavailable',
  branchPaths: null,
  categories: [],
  types: [],
  projects: [],
  diagnostics: ['Add --coverage-output-format xml.'],
};

test('a run without branch coverage says why in the tab itself', () => {
  const text = textOf(reportScript.buildCoverageReport(unavailable));
  assert.ok(text.includes('Branch coverage unavailable'));
  assert.ok(text.includes('Add --coverage-output-format xml.'));
});

test('a run still waiting for its coverage gives no reason', () => {
  const text = textOf(reportScript.buildCoverageReport({ ...unavailable, status: 'pending', diagnostics: [] }));
  assert.equal(text, 'Waiting for coverage data');
});
