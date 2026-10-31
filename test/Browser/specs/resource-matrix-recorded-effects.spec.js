// How recorded effects and relationships the sample does not produce on its own appear in the
// matrix: three inputs to one action, relationships produced by Update or Read, repeated reads,
// custom action names, and one pair of resources related twice. Each test renders a one-scenario
// fixture (built at the bottom of this file) and opens its card.
const { test, expect } = require('../support/fixtures');
const { SAMPLE } = require('../support/sample-scenarios');
const { WIDE_VIEWPORT, onlyScenario } = require('../support/resource-matrix');
const { STRAIGHT_PATH, focusedSnapshot, PATH_START } = require('../support/resource-matrix-measure');

test.use({ viewport: WIDE_VIEWPORT });

/** Renders `model` as `name`, opens the card of the scenario titled `title`, and returns it. */
async function openFixture(openReport, { model, name, title = SAMPLE.travelReminder }) {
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
  expect(starts[1]).toBeGreaterThan(starts[0]);
  expect(Math.abs(starts[2] - starts[1] - (starts[1] - starts[0])), 'evenly spaced').toBeLessThan(0.1);
  expect(Math.abs(starts[1] - cellCenter), 'centred on the action row').toBeLessThan(1);
  expect(paths).toHaveLength(3);
  for (const path of paths) expect(path, 'straight').toMatch(STRAIGHT_PATH);
});

for (const effect of ['Update', 'Read']) {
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
    await events.nth(index).focus();
    expect(await focusedSnapshot(page)).toBe(JSON.stringify({ Version: version }));
    await expect(
      page.locator('.resource-hover-event'),
      'the inspector shows the action, without a step-relative timestamp',
    ).toHaveText(step.effects[index].actionName ?? step.effects[index].effect);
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

/**
 * The connections of the first row that has any (arrows excluded): their start heights, sorted,
 * the centre of the row's first matrix cell relative to the row, and their paths.
 */
function connectionBundle(page) {
  return page
    .locator('.matrix-row')
    .filter({ has: page.locator('.matrix-connection') })
    .first()
    .evaluate((row, pattern) => {
      const paths = Array.from(row.querySelectorAll('.matrix-connection path:not(.matrix-arrow)'));
      const bounds = row.getBoundingClientRect();
      const cell = row.querySelector('.matrix-cell').getBoundingClientRect();
      return {
        starts: paths.map((path) => Number(path.getAttribute('d').match(new RegExp(pattern))[2])).sort((a, b) => a - b),
        cellCenter: (cell.top + cell.bottom) / 2 - bounds.top,
        paths: paths.map((path) => path.getAttribute('d')),
      };
    }, PATH_START.source);
}

/** The aria-labels of every connection on the page. */
const connectionLabels = (page) =>
  page.locator('.matrix-connection').evaluateAll((nodes) => nodes.map((node) => node.getAttribute('aria-label')));

// ---------------------------------------------------------------------------------------------
// Fixtures used only by this file. Each changes the test's own copy of the sample model in place
// and returns it (with anything else its comment names).

/** The travel reminder's link from the produced resource to its Patient input. */
const patientLink = (scenario) => scenario.links.find((link) => link.role === 'Patient');

/** The step that created the resource `resourceId`. */
const stepCreating = (scenario, resourceId) =>
  scenario.steps.find((step) =>
    step.effects.some((effect) => effect.resourceId === resourceId && effect.effect === 'Create'),
  );

/**
 * The travel reminder alone, where the step that creates the linked resource also reads a third
 * resource ("Companion") linked as another Patient. The sample's actions take at most two inputs;
 * three show whether the connections spread out evenly around the action row.
 */
function threeInputFixture(model) {
  const scenario = onlyScenario(model, SAMPLE.travelReminder).scenarios[0];
  const reference = patientLink(scenario);
  const producer = stepCreating(scenario, reference.sourceId);
  const companion = { ...scenario.resources[0], id: 'bundle-extra', key: 'Companion', label: 'Companion' };
  scenario.resources.push(companion);
  const read = producer.effects.find((effect) => effect.effect === 'Read');
  producer.effects.push({ ...read, resourceId: companion.id, key: companion.key, label: companion.label });
  scenario.links.push({ ...reference, targetId: companion.id, targetKey: companion.key });
  return model;
}

/**
 * The travel reminder alone, with the effect that produced the Patient-linked resource changed
 * from Create to `effect` ('Update' or 'Read'). A relationship is recorded on whatever action
 * produced it, so its connection must survive the change.
 */
function producerEffectFixture(model, effect) {
  const scenario = onlyScenario(model, SAMPLE.travelReminder).scenarios[0];
  const reference = patientLink(scenario);
  const producer = stepCreating(scenario, reference.sourceId);
  producer.effects.find(
    (candidate) => candidate.resourceId === reference.sourceId && candidate.effect === 'Create',
  ).effect = effect;
  return model;
}

/**
 * The travel reminder alone, where the edit step's title mentions the edited patient with a
 * snapshot of its own ({"City":"before-edit-title-fixture"}) that differs from the snapshot the
 * Update event captured. Returns the event's snapshot too: inspecting the action must show that one.
 */
function differingTitleSnapshotFixture(model) {
  const scenario = onlyScenario(model, SAMPLE.travelReminder).scenarios[0];
  const editStep = scenario.steps.find((step) => step.effects.some((effect) => effect.effect === 'Update'));
  const captured = editStep.effects.find((effect) => effect.effect === 'Update');
  editStep.titleMessage = {
    text: editStep.displayName,
    parts: [
      { text: 'Given ' },
      { text: 'the patient', resourceId: captured.resourceId, data: '{"City":"before-edit-title-fixture"}' },
    ],
  };
  return { model, eventSnapshot: captured.data };
}

/**
 * The travel reminder alone, where the first ordinary step with effects has no logs, notes or
 * attachments and reads the same resource twice, capturing {"Version":1} then {"Version":2}.
 * Returns that step too.
 */
function repeatedReadFixture(model) {
  const scenario = onlyScenario(model, SAMPLE.travelReminder).scenarios[0];
  const step = scenario.steps.find((candidate) => candidate.effects.length && !candidate.isLifecycle);
  const seed = step.effects[0];
  Object.assign(step, { logs: [], logMessages: [], notes: [], noteMessages: [], attachments: [] });
  delete step.traceId;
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
function customActionFixture(model) {
  const scenario = onlyScenario(model, SAMPLE.travelReminder).scenarios[0];
  const step = scenario.steps.find((candidate) => candidate.effects.length);
  const effect = step.effects[0];
  Object.assign(effect, { effect: 'Update', actionName: 'Approve <now>', label: 'Jane <Doe>' });
  step.effects.push({ ...effect, actionName: 'Audited', data: null });
  step.effects.push({ ...effect, actionName: 'Approve <now>', data: null });
  return model;
}

/**
 * The registry booking alone, plus a later step that updates both ends of the Patient link again,
 * now linked in the role 'Payer'. Returns that original Patient link too. The same pair of
 * resources related twice must keep two connections, one per recorded relationship.
 */
function laterConsumptionFixture(model) {
  const scenario = onlyScenario(model, SAMPLE.registryBooking).scenarios[0];
  const reference = patientLink(scenario);
  const source = stepCreating(scenario, reference.sourceId);
  const target = source.effects.find((effect) => effect.resourceId === reference.targetId && effect.effect === 'Read');
  const produced = source.effects.find(
    (effect) => effect.resourceId === reference.sourceId && effect.effect === 'Create',
  );
  scenario.steps.push({
    ...source,
    stepId: 'history-later',
    label: 'later',
    displayName: 'Later consumption of a referenced input',
    titleMessage: null,
    effects: [
      { ...target, effect: 'Update', actionName: null },
      { ...produced, effect: 'Update', actionName: null },
    ],
  });
  scenario.links.push({ ...reference, role: 'Payer' });
  return { model, reference };
}
