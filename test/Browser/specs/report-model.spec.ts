// Guards support/report-model.ts against drift from the C# report model, using the real sample report.
//
// report-model.ts is written by hand to mirror HtmlReportModel.cs and ReportCoverage.cs, and every
// test trusts it. So this spec reads the interfaces' declared properties from that file (with the
// TypeScript compiler API) and compares them with the objects in the sample's model JSON:
//   - every key the sample's objects carry is declared, so a field added in C# fails here;
//   - every property declared without `?` is present on every object of its kind, so a C# field
//     that was removed or renamed fails here (optional properties are the ones C# leaves out);
//   - every interface has objects in the sample to check, unless it is listed in NOT_IN_SAMPLE.
// WHERE_IN_MODEL says where each interface's objects live in the JSON, and must name every
// interface the file exports.
//
// These tests read the sample's model only; none of them opens the report.
import fs from 'node:fs';
import path from 'node:path';
import ts from 'typescript';
import { test, expect } from '../support/fixtures.ts';
import type { ReportModel } from '../support/report-model.ts';

const MODEL_FILE = path.join(import.meta.dirname, '../support/report-model.ts');

/**
 * Where the objects of each interface live in the model JSON, as paths from the root: `a.b` is the
 * object in property b of a, `a[]` every element of the array in a. A path that reaches null or a
 * left-out property contributes no objects. An interface may live in several places.
 */
const WHERE_IN_MODEL: Record<string, string[]> = {
  ReportModel: [''],
  StatementResource: ['statementCoverage[]'],
  StatementSnapshot: ['statementCoverage[].snapshot'],
  StatementMethod: ['statementCoverage[].snapshot.methods[]'],
  StatementSpan: ['statementCoverage[].snapshot.methods[].spans[]'],
  StatementHits: ['statementCoverage[].snapshot.hits[]'],
  RecordedActivity: ['statementCoverage[].snapshot.activities[]'],
  StatementSource: ['statementCoverage[].snapshot.sources[]'],
  ReportSummary: ['summary'],
  ReportScenario: ['scenarios[]'],
  ReportTag: ['scenarios[].tags[]'],
  ReportStep: ['scenarios[].steps[]'],
  Guard: ['scenarios[].steps[].guards[]'],
  ReportDependency: ['scenarios[].steps[].dependencies[]'],
  ReportMessage: [
    'scenarios[].steps[].titleMessage',
    'scenarios[].steps[].noteMessages[]',
    'scenarios[].steps[].logMessages[]',
  ],
  ReportMessagePart: [
    'scenarios[].steps[].titleMessage.parts[]',
    'scenarios[].steps[].noteMessages[].parts[]',
    'scenarios[].steps[].logMessages[].parts[]',
  ],
  ReportAttachment: ['scenarios[].steps[].attachments[]'],
  ReportEffect: ['scenarios[].steps[].effects[]'],
  ReportResource: ['scenarios[].resources[]'],
  ReportResourceEvent: ['scenarios[].resources[].events[]'],
  ReportLink: ['scenarios[].links[]'],
  ReportCoverage: ['coverage'],
  ReportCoverageProject: ['coverage.projects[]'],
  ReportCoveragePart: ['coverage.types[].methods[].sources[].branches[].parts[]'],
  ReportSourceRange: ['coverage.types[].methods[].sources[].branches[].parts[].ranges[]'],
  ReportCoverageBranchPaths: ['coverage.branchPaths'],
  ReportCoverageCategory: [
    'coverage.categories[]',
    'coverage.types[].categories[]',
    'coverage.types[].methods[].categories[]',
  ],
  ReportCoverageCounts: [
    'coverage.categories[].counts',
    'coverage.types[].categories[].counts',
    'coverage.types[].methods[].categories[].counts',
  ],
  ReportCoverageType: ['coverage.types[]'],
  ReportCoverageMethod: ['coverage.types[].methods[]'],
  ReportCoverageSource: ['coverage.types[].methods[].sources[]'],
  ReportCoverageExecution: ['coverage.types[].methods[].sources[].execution[]'],
  ReportCoverageToken: ['coverage.types[].methods[].sources[].tokens[]'],
  ReportCoverageBranch: ['coverage.types[].methods[].sources[].branches[]'],
};

/**
 * Interfaces the sample has no objects of, each with the reason. Their fields go unchecked, so keep
 * this short; an interface listed here that the sample does have fails the check, so the list
 * cannot go stale.
 */
const NOT_IN_SAMPLE: Partial<Record<string, string>> = {
  ...Object.fromEntries(
    [
      'StatementResource',
      'StatementSnapshot',
      'StatementMethod',
      'StatementSpan',
      'StatementHits',
      'RecordedActivity',
      'StatementSource',
    ].map((name) => [name, 'Statement capture is enabled in the Aspire trace suite.']),
  ),
  ReportCoverageBranchPaths: "the sample's coverage data has no branch path totals, so coverage.branchPaths is null",
};

/** A declared property: whether it may be left out (`name?: T`). */
type Declared = Map<string, { optional: boolean }>;

/** The exported interfaces of report-model.ts with their declared properties. */
function declaredInterfaces(): Map<string, Declared> {
  const source = ts.createSourceFile(MODEL_FILE, fs.readFileSync(MODEL_FILE, 'utf8'), ts.ScriptTarget.Latest);
  const interfaces = new Map<string, Declared>();
  for (const statement of source.statements) {
    if (!ts.isInterfaceDeclaration(statement) || !isExported(statement)) continue;
    if (statement.heritageClauses)
      throw new Error(`${statement.name.text} extends another type; read its members too.`);
    interfaces.set(statement.name.text, propertiesOf(statement, source));
  }
  return interfaces;
}

function isExported(statement: ts.InterfaceDeclaration): boolean {
  return statement.modifiers?.some((modifier) => modifier.kind === ts.SyntaxKind.ExportKeyword) ?? false;
}

function propertiesOf(declaration: ts.InterfaceDeclaration, source: ts.SourceFile): Declared {
  const properties: Declared = new Map();
  for (const member of declaration.members) {
    if (!ts.isPropertySignature(member)) {
      throw new Error(`${declaration.name.text} has a member that is not a property: ${member.getText(source)}`);
    }
    properties.set(member.name.getText(source), { optional: member.questionToken !== undefined });
  }
  return properties;
}

const isObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/** The JSON objects at `where` (see WHERE_IN_MODEL), each with the concrete path it was found at. */
function objectsAt(root: unknown, where: string): { at: string; object: Record<string, unknown> }[] {
  let found: { at: string; value: unknown }[] = [{ at: '', value: root }];
  for (const segment of where === '' ? [] : where.split('.')) {
    const name = segment.replace(/\[\]$/, '');
    const children = found.map(({ at, value }) => ({
      at: at === '' ? name : `${at}.${name}`,
      value: isObject(value) ? value[name] : undefined,
    }));
    found = segment.endsWith('[]') ? children.flatMap(elementsOf) : children;
  }
  return found.flatMap(({ at, value }) => (isObject(value) ? [{ at, object: value }] : []));
}

function elementsOf({ at, value }: { at: string; value: unknown }): { at: string; value: unknown }[] {
  return Array.isArray(value)
    ? value.map((element: unknown, index) => ({ at: `${at}[${index}]`, value: element }))
    : [];
}

interface Drift {
  /** How many objects of this kind the sample has. */
  objects: number;
  /** `key (at path)` for each key the interface does not declare. */
  undeclared: string[];
  /** `property (at path)` for each required property an object does not have. */
  missing: string[];
}

/** Compares the sample's objects of one interface with its declared properties. */
function driftOf(model: ReportModel, declared: Declared, where: string[]): Drift {
  const objects = where.flatMap((place) => objectsAt(model, place));
  const required = [...declared].filter(([, { optional }]) => !optional).map(([name]) => name);
  const undeclared = objects.flatMap(({ at, object }) =>
    Object.keys(object)
      .filter((key) => !declared.has(key))
      .map((key) => `${key} (at ${at})`),
  );
  const missing = objects.flatMap(({ at, object }) =>
    required.filter((name) => !(name in object)).map((name) => `${name} (at ${at || 'the root'})`),
  );
  // One example of each problem is enough to act on; keep the failure message short.
  const nameOf = (entry: string): string | undefined => entry.split(' ')[0];
  const firstPerName = (entries: string[]): string[] =>
    entries.filter((entry, index) => entries.findIndex((other) => nameOf(other) === nameOf(entry)) === index);
  return { objects: objects.length, undeclared: firstPerName(undeclared), missing: firstPerName(missing) };
}

const DECLARED = declaredInterfaces();

/** The declared properties of `name`; the first test checks that the table only names exports. */
function declaredOf(name: string): Declared {
  const declared = DECLARED.get(name);
  if (!declared) throw new Error(`report-model.ts does not export an interface ${name}.`);
  return declared;
}

test('the table says where every interface of report-model.ts lives in the model JSON', () => {
  expect([...DECLARED.keys()].sort(), 'exported interfaces of report-model.ts').toEqual(
    Object.keys(WHERE_IN_MODEL).sort(),
  );
  for (const name of Object.keys(NOT_IN_SAMPLE)) expect(Object.keys(WHERE_IN_MODEL)).toContain(name);
});

for (const [name, where] of Object.entries(WHERE_IN_MODEL)) {
  test(`${name} declares exactly the fields of the sample's objects`, ({ sample }) => {
    const drift = driftOf(sample, declaredOf(name), where);
    const reason = NOT_IN_SAMPLE[name];
    expect(drift.objects > 0, `the sample has ${name} objects (or NOT_IN_SAMPLE lists it): ${reason ?? ''}`).toBe(
      reason === undefined,
    );
    expect.soft(drift.undeclared, `keys in the sample that ${name} does not declare`).toEqual([]);
    expect(drift.missing, `required ${name} properties missing from the sample`).toEqual([]);
  });
}
