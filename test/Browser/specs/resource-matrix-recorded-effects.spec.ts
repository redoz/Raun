// How recorded effects and relationships the sample does not produce on its own appear in the
// matrix: three inputs to one action, relationships produced by Update or Read, repeated reads,
// custom action names, and one pair of resources related twice. Each test renders a one-scenario
// fixture (built at the bottom of this file) and opens its card.
import type { Page } from '@playwright/test';
import { test, expect, type OpenReport } from '../support/fixtures.ts';
import type { ScenarioCard } from '../support/report-page.ts';
import type { ReportLink, ReportModel, ReportScenario, ReportStep } from '../support/report-model.ts';
import { SAMPLE } from '../support/sample-scenarios.ts';
import { WIDE_VIEWPORT, defined, onlyScenario } from '../support/resource-matrix.ts';
import { STRAIGHT_PATH, focusedSnapshot, PATH_START } from '../support/resource-matrix-measure.ts';

test.use({ viewport: WIDE_VIEWPORT });

interface FixtureToOpen {
  model: ReportModel;
  name: string;
  /** The card to open; default: the travel reminder. */
  title?: string;
}

/** Renders `model` as `name`, opens the card of the scenario titled `title`, and returns it. */
async function openFixture(
  openReport: OpenReport,
  { model, name, title = SAMPLE.travelReminder }: FixtureToOpen,
): Promise<ScenarioCard> {
  const card = (await openReport({ model, name })).card(title);
  await card.open();
  return card;
}

test('three inputs form an evenly spaced, straight bundle centred on the action row', async ({
  openReport,
  sample,
  page,
}) => {
  await openFixture(openReport, { model: threeInputFixture(sample), name: 'resource-matrix-three-inputs' });

  const { starts, cellCenter, paths } = await connectionBundle(page);

  expect(starts).toHaveLength(3);
  const [first = NaN, second = NaN, third = NaN] = starts;
  expect(second).toBeGreaterThan(first);
  expect(Math.abs(third - second - (second - first)), 'evenly spaced').toBeLessThan(0.1);
  expect(Math.abs(second - cellCenter), 'centred on the action row').toBeLessThan(1);
  expect(paths).toHaveLength(3);
  for (const path of paths) expect(path, 'straight').toMatch(STRAIGHT_PATH);
});

for (const effect of ['Update', 'Read'] as const) {
  test(`a relationship produced by ${effect} keeps its connection`, async ({ openReport, sample, page }) => {
    await openFixture(openReport, {
      model: producerEffectFixture(sample, effect),
      name: `resource-matrix-${effect.toLowerCase()}-relationship`,
    });

    const labels = await connectionLabels(page);
    expect(labels.some((label) => label.includes(`Patient → ${effect}`))).toBe(true);
  });
}

test('inspecting an action shows its event snapshot, even when its title holds a different one', async ({
  openReport,
  sample,
  page,
}) => {
  const { model, eventSnapshot } = differingTitleSnapshotFixture(sample);
  await openFixture(openReport, { model, name: 'resource-matrix-snapshot-fixture' });

  await page.getByRole('button', { name: /^Update Patient:.*Show evidence/ }).click();

  expect(await focusedSnapshot(page)).toBe(eventSnapshot);
});

test('a resource read twice in one step keeps both snapshots, without timestamps or an extra panel', async ({
  openReport,
  sample,
  page,
}) => {
  const { model, step } = repeatedReadFixture(sample);
  await openFixture(openReport, { model, name: 'resource-matrix-event-snapshots' });
  const row = page
    .locator('.step-entry')
    .filter({ has: page.locator('.matrix-event') })
    .first();
  const events = row.locator('.matrix-event');

  await expect(row.locator('.step-body,.step-logs-toggle'), 'events alone create no expansion panel').toHaveCount(0);
  await expect(events, 'both captured states remain').toHaveCount(2);
  for (const [index, version] of [1, 2].entries()) {
    const recorded = defined(step.effects[index], `recorded read ${index}`);
    await events.nth(index).focus();
    expect(await focusedSnapshot(page)).toBe(JSON.stringify({ Version: version }));
    await expect(
      page.locator('.resource-hover-event'),
      'the inspector shows the action, without a step-relative timestamp',
    ).toHaveText(recorded.actionName ?? recorded.effect);
    expect(await events.nth(index).getAttribute('aria-label'), 'nor does the accessible label').not.toContain(
      'from step start',
    );
    await page.keyboard.press('Escape');
  }
});

test('custom action names show as text, stay separate when equal, and keep their effect', async ({
  openReport,
  sample,
  page,
}) => {
  await openFixture(openReport, { model: customActionFixture(sample), name: 'custom-actions' });
  const approvals = page.locator('.matrix-event').filter({ hasText: 'Approve <now>' });

  await expect(approvals, 'equal action labels remain separate recorded effects').toHaveCount(2);
  await expect(approvals.first(), 'custom names preserve effect semantics').toHaveAttribute(
    'data-matrix-effect',
    'Update',
  );
  await expect(page.locator('.matrix-event').filter({ hasText: 'Audited' }), 'default custom names show').toHaveCount(
    1,
  );
  await approvals.first().focus();
  expect(await page.locator('.resource-hover-event').textContent()).toMatch(/Approve <now>/);
  await page.screenshot({ path: test.info().outputPath('custom-actions.png'), fullPage: true });
});

test('a pair of resources related twice keeps a connection for each relationship', async ({
  openReport,
  sample,
  page,
}) => {
  const { model, reference } = laterConsumptionFixture(sample);
  await openFixture(openReport, { model, name: 'relationship-history', title: SAMPLE.registryBooking });

  const labels = await connectionLabels(page);
  const target = `${reference.targetType} ${reference.targetKey} `;
  expect(
    labels.some((label) => label.startsWith(`${target}Patient → Create`)),
    'the original reference keeps its connection',
  ).toBe(true);
  expect(
    labels.some((label) => label.startsWith(`${target}Payer → Update`)),
    'the later consumption of the same pair keeps its own connection',
  ).toBe(true);
});

// ---------------------------------------------------------------------------------------------
// Measurements used only by this file. Each runs in the page and returns plain numbers or strings.

interface ConnectionBundle {
  /** Start heights of the connections, from the row's top, sorted. */
  starts: number[];
  /** Centre of the row's first matrix cell, from the row's top. */
  cellCenter: number;
  paths: (string | null)[];
}

/**
 * The connections of the first row that has any (arrows excluded): their start heights, sorted,
 * the centre of the row's first matrix cell relative to the row, and their paths.
 */
function connectionBundle(page: Page): Promise<ConnectionBundle> {
  return page
    .locator('.matrix-row')
    .filter({ has: page.locator('.matrix-connection') })
    .first()
    .evaluate((row, pattern) => {
      const paths = Array.from(row.querySelectorAll('.matrix-connection path:not(.matrix-arrow)'));
      const bounds = row.getBoundingClientRect();
      const cellElement = row.querySelector('.matrix-cell');
      if (!cellElement) throw new Error('a matrix row with connections has no cell');
      const cell = cellElement.getBoundingClientRect();
      const startOf = (path: Element): number => {
        const d = path.getAttribute('d') ?? '';
        const start = new RegExp(pattern).exec(d);
        if (!start) throw new Error(`connection path '${d}' does not start with a move`);
        return Number(start[2]);
      };
      return {
        starts: paths.map(startOf).sort((a, b) => a - b),
        cellCenter: (cell.top + cell.bottom) / 2 - bounds.top,
        paths: paths.map((path) => path.getAttribute('d')),
      };
    }, PATH_START.source);
}

/** The aria-labels of every connection on the page; a connection without one is an error. */
const connectionLabels = (page: Page): Promise<string[]> =>
  page.locator('.matrix-connection').evaluateAll((nodes) =>
    nodes.map((node) => {
      const label = node.getAttribute('aria-label');
      if (label === null) throw new Error('a matrix connection has no aria-label');
      return label;
    }),
  );

// ---------------------------------------------------------------------------------------------
// Fixtures used only by this file. Each changes the test's own copy of the sample model in place
// and returns it (with anything else its comment names).

/** The one scenario left in `model` after onlyScenario. */
const soleScenario = (model: ReportModel, displayName: string): ReportScenario =>
  defined(onlyScenario(model, displayName).scenarios[0], `the scenario '${displayName}'`);

/** The travel reminder's link from the produced resource to its Patient input. */
const patientLink = (scenario: ReportScenario): ReportLink =>
  defined(
    scenario.links.find((link) => link.role === 'Patient'),
    `a Patient link in '${scenario.displayName}'`,
  );

/** The step that created the resource `resourceId`. */
const stepCreating = (scenario: ReportScenario, resourceId: string | null): ReportStep =>
  defined(
    scenario.steps.find((step) =>
      step.effects.some((effect) => effect.resourceId === resourceId && effect.effect === 'Create'),
    ),
    `a step creating resource ${resourceId ?? '(no id)'}`,
  );

/**
 * The travel reminder alone, where the step that creates the linked resource also reads a third
 * resource ("Companion") linked as another Patient. The sample's actions take at most two inputs;
 * three show whether the connections spread out evenly around the action row.
 */
function threeInputFixture(model: ReportModel): ReportModel {
  const scenario = soleScenario(model, SAMPLE.travelReminder);
  const reference = patientLink(scenario);
  const producer = stepCreating(scenario, reference.sourceId);
  const firstResource = defined(scenario.resources[0], 'a resource of the travel reminder');
  const companion = { ...firstResource, id: 'bundle-extra', key: 'Companion', label: 'Companion' };
  scenario.resources.push(companion);
  const read = defined(
    producer.effects.find((effect) => effect.effect === 'Read'),
    'a Read in the producing step',
  );
  producer.effects.push({ ...read, resourceId: companion.id, key: companion.key, label: companion.label });
  scenario.links.push({ ...reference, targetId: companion.id, targetKey: companion.key });
  return model;
}

/**
 * The travel reminder alone, with the effect that produced the Patient-linked resource changed
 * from Create to `effect` ('Update' or 'Read'). A relationship is recorded on whatever action
 * produced it, so its connection must survive the change.
 */
function producerEffectFixture(model: ReportModel, effect: 'Update' | 'Read'): ReportModel {
  const scenario = soleScenario(model, SAMPLE.travelReminder);
  const reference = patientLink(scenario);
  const producer = stepCreating(scenario, reference.sourceId);
  const created = defined(
    producer.effects.find((candidate) => candidate.resourceId === reference.sourceId && candidate.effect === 'Create'),
    'the Create of the linked resource',
  );
  created.effect = effect;
  return model;
}

/**
 * The travel reminder alone, where the edit step's title mentions the edited patient with a
 * snapshot of its own ({"City":"before-edit-title-fixture"}) that differs from the snapshot the
 * Update event captured. Returns the event's snapshot too: inspecting the action must show that one.
 */
function differingTitleSnapshotFixture(model: ReportModel): { model: ReportModel; eventSnapshot: string | null } {
  const scenario = soleScenario(model, SAMPLE.travelReminder);
  const editStep = defined(
    scenario.steps.find((step) => step.effects.some((effect) => effect.effect === 'Update')),
    'a step with an Update',
  );
  const captured = defined(
    editStep.effects.find((effect) => effect.effect === 'Update'),
    'the Update',
  );
  editStep.titleMessage = {
    text: editStep.displayName,
    parts: [
      { text: 'Given ', resourceId: null, data: null, dataTruncated: false },
      {
        text: 'the patient',
        resourceId: captured.resourceId,
        data: '{"City":"before-edit-title-fixture"}',
        dataTruncated: false,
      },
    ],
  };
  return { model, eventSnapshot: captured.data };
}

/**
 * The travel reminder alone, where the first ordinary step with effects has no logs, notes,
 * attachments or trace and reads the same resource twice, capturing {"Version":1} then
 * {"Version":2}. Returns that step too.
 */
function repeatedReadFixture(model: ReportModel): { model: ReportModel; step: ReportStep } {
  const scenario = soleScenario(model, SAMPLE.travelReminder);
  const step = defined(
    scenario.steps.find((candidate) => candidate.effects.length > 0 && !candidate.isLifecycle),
    'an ordinary step with effects',
  );
  const seed = defined(step.effects[0], 'an effect of that step');
  Object.assign(step, { logs: [], logMessages: [], notes: [], noteMessages: [], attachments: [], traceId: null });
  step.effects = [
    { ...seed, effect: 'Read', data: '{"Version":1}', offsetMs: step.offsetMs + 10 },
    { ...seed, effect: 'Read', data: '{"Version":2}', offsetMs: step.offsetMs + 20 },
  ];
  return { model, step };
}

/**
 * The travel reminder alone, where the first step with effects records three Updates of the same
 * resource: 'Approve <now>' with a snapshot, 'Audited' without, and 'Approve <now>' again without.
 * The angle brackets check that custom action names and labels are shown as text, not markup.
 */
function customActionFixture(model: ReportModel): ReportModel {
  const scenario = soleScenario(model, SAMPLE.travelReminder);
  const step = defined(
    scenario.steps.find((candidate) => candidate.effects.length > 0),
    'a step with effects',
  );
  const effect = defined(step.effects[0], 'an effect of that step');
  Object.assign(effect, { effect: 'Update', actionName: 'Approve <now>', label: 'Jane <Doe>' });
  step.effects.push({ ...effect, actionName: 'Audited', data: null });
  step.effects.push({ ...effect, actionName: 'Approve <now>', data: null });
  return model;
}

/**
 * The registry booking alone, plus a later step that updates both ends of the Patient link again
 * (as plain Updates, without an action name), now linked in the role 'Payer'. Returns that
 * original Patient link too. The same pair of resources related twice must keep two connections,
 * one per recorded relationship.
 */
function laterConsumptionFixture(model: ReportModel): { model: ReportModel; reference: ReportLink } {
  const scenario = soleScenario(model, SAMPLE.registryBooking);
  const reference = patientLink(scenario);
  const source = stepCreating(scenario, reference.sourceId);
  const target = defined(
    source.effects.find((effect) => effect.resourceId === reference.targetId && effect.effect === 'Read'),
    'the Read of the link target',
  );
  const produced = defined(
    source.effects.find((effect) => effect.resourceId === reference.sourceId && effect.effect === 'Create'),
    'the Create of the link source',
  );
  scenario.steps.push({
    ...source,
    stepId: 'history-later',
    label: 'later',
    displayName: 'Later consumption of a referenced input',
    titleMessage: null,
    // No action name: left out of the JSON, as Raun writes an effect that has none.
    effects: [
      { ...target, effect: 'Update', actionName: undefined },
      { ...produced, effect: 'Update', actionName: undefined },
    ],
  });
  scenario.links.push({ ...reference, role: 'Payer' });
  return { model, reference };
}
