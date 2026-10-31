// The resource matrix: the columns ("lanes") a scenario card shows beside its step rows, one per
// resource the scenario touched, with a marker ("event") in each row that created, read, updated or
// deleted that resource. When the lanes do not fit, they fold into one activity column that opens
// the full lanes in a popover.
//
// This module names the scenarios of the AppointmentTests sample the matrix checks rely on, builds
// the synthetic reports that the sample cannot produce on its own, and measures the rendered matrix.
// Measurements return plain numbers and strings; the specs decide what is right.
const { expectNear } = require('./layout');
const { expect } = require('@playwright/test');
const { noteOffsetsFromTitles, timingBackgroundsBesideNotes } = require('./resource-matrix-measure');

/** Most checks were written against a wide desktop window; geometry tolerances assume it. */
const MATRIX_VIEWPORT = { width: 1600, height: 1100 };
/** Wide enough that even the crowded fixture's lanes fit inline. */
const WIDE_VIEWPORT = { width: 2400, height: 1100 };

/** Scenarios of the sample, by display name. */
const SAMPLE = {
  // Patient edits, relationships between resources, step notes and logs: the richest matrix.
  travelReminder: 'out-of-town patients get a travel reminder',
  // One patient seen as a registry row, a domain object and a string key.
  registryBooking: 'registered patient books by ID',
  // Five resources: the busiest card, and the base of the failure and crowded fixtures.
  reschedule: 'patient reschedules to a later slot',
  bulkImport: 'bulk user import',
  // Steps that fork and join through named prerequisites.
  parallelArrange: 'customer books with parallel arrange',
  // Real if/switch arms in the scenario source.
  priorityBooking: 'priority patients get an urgent appointment',
  bookingOutcomes: 'a booking either lands, waits, or is refused',
};

function scenarioNamed(model, displayName) {
  const scenario = model.scenarios.find((candidate) => candidate.displayName === displayName);
  if (!scenario) throw new Error(`The sample has no scenario named '${displayName}'`);
  return scenario;
}

/** A scenario gets a matrix when it declared resources or any step recorded an effect. */
const hasResources = (scenario) =>
  scenario.resources.length > 0 || scenario.steps.some((step) => step.effects.length > 0);

const effectsOf = (scenario) => scenario.steps.flatMap((step) => step.effects);

// ---------------------------------------------------------------------------------------------
// Synthetic reports. Each builder takes the test's own copy of the sample model, changes it in
// place and returns it. Most keep a single scenario so the page holds exactly one card.
// ---------------------------------------------------------------------------------------------

/** The model with only the scenario named `displayName` left in it. */
function onlyScenario(model, displayName) {
  model.scenarios = [scenarioNamed(model, displayName)];
  return model;
}

/**
 * The reschedule scenario on its own, failed in its first Then step. The sample passes everywhere,
 * so this is how the matrix is seen next to failure evidence (which opens by itself).
 */
function failureFixture(model) {
  const scenario = scenarioNamed(model, SAMPLE.reschedule);
  model.scenarios = [scenario];
  scenario.scenarioId = 'matrix-failure-fixture';
  scenario.displayName += ' (failure fixture)';
  scenario.status = 'failed';
  const failedStep = scenario.steps.find((step) => !step.isLifecycle && step.phase === 'Then');
  failedStep.status = 'failed';
  failedStep.exception = 'Matrix failure fixture: expected the appointment to use the later slot.';
  model.summary = { ...model.summary, passed: 0, failed: 1, skipped: 0 };
  return model;
}

/**
 * The failure fixture plus eight more resources of the first resource's type, all created by the
 * first ordinary step, and an 80-line exception. Thirteen lanes do not fit beside the steps at
 * 1600px, so the card shows its one activity column and the lanes popover instead; the long
 * exception makes the card tall enough to scroll the report under the popover.
 */
function crowdedFixture(model) {
  failureFixture(model);
  const scenario = model.scenarios[0];
  const seed = scenario.resources[0];
  const arrange = scenario.steps.find((step) => !step.isLifecycle);
  for (let index = 0; index < 8; index++) {
    const resource = { ...seed, id: `matrix-fixture-${index}`, key: `fixture-${index}`, events: [] };
    scenario.resources.push(resource);
    arrange.effects.push({
      effect: 'Create',
      type: seed.type,
      key: resource.key,
      resourceId: resource.id,
      offsetMs: 0,
      data: null,
    });
  }
  scenario.displayName = 'Many resources (matrix fixture)';
  scenario.steps.find((step) => step.status === 'failed').exception = Array.from(
    { length: 80 },
    (_, line) => `Exception detail ${line}`,
  ).join('\n');
  return model;
}

const SOURCE_URLS = {
  method: 'https://github.com/example/repo/blob/abc123/tests/Booking.cs#L42',
  type: 'https://github.com/example/repo/blob/abc123/tests/Booking.cs#L12',
};

/** The travel reminder alone, with source links for its method and class (the sample has none). */
function sourceLinkFixture(model) {
  const scenario = scenarioNamed(onlyScenario(model, SAMPLE.travelReminder), SAMPLE.travelReminder);
  scenario.sourceUrl = SOURCE_URLS.method;
  scenario.typeSourceUrl = SOURCE_URLS.type;
  return model;
}

/** The travel reminder's link from the produced resource to its Patient input. */
const patientLink = (scenario) => scenario.links.find((link) => link.role === 'Patient');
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

/** A copy of the model with only `scenario` in it (the step-graph checks keep the sample intact). */
const withScenarios = (model, ...scenarios) => ({ ...model, scenarios });

/** Prerequisites of the nested-dependencies fixture, by step index: A; B,C,D after A; E,F after D; J after B,C; K after E,F,J. */
const NESTED_STEPS = ['A', 'B', 'C', 'D', 'E', 'F', 'J', 'K'];
const NESTED_PREREQUISITES = [[], [0], [0], [0], [3], [3], [1, 2], [4, 5, 6]];

/** A step with nothing but a name and its prerequisites, shaped like the parallel-arrange steps. */
function bareStep(base, index, name, dependsOn) {
  return {
    ...base,
    index,
    stepId: `nested-${name}`,
    displayName: name,
    dependsOn,
    dependencies: null,
    guards: null,
    arms: null,
    effects: [],
    logs: [],
    logMessages: [],
    notes: [],
    noteMessages: [],
    attachments: [],
    titleMessage: { text: name, parts: [{ text: name }] },
  };
}

/**
 * A scenario without resources whose eight steps nest forks inside joins (NESTED_PREREQUISITES).
 * The sample only forks and joins once; nesting shows no real connection is dropped or merged.
 */
function nestedDependencyScenario(model) {
  const parallel = structuredClone(scenarioNamed(model, SAMPLE.parallelArrange));
  const base = parallel.steps.find((step) => !step.isLifecycle);
  return {
    ...parallel,
    scenarioId: 'nested-dependencies',
    displayName: 'nested dependencies',
    resources: [],
    links: [],
    steps: NESTED_STEPS.map((name, index) => bareStep(base, index, name, NESTED_PREREQUISITES[index])),
  };
}

/** Thirty steps in one chain, each after the one before: does the timing graph scale? */
function longChainScenario(model) {
  const nested = nestedDependencyScenario(model);
  const steps = Array.from({ length: 30 }, (_, index) => ({
    ...nested.steps[0],
    index,
    stepId: `wide-${index}`,
    displayName: `Step ${index}`,
    dependsOn: index ? [index - 1] : [],
  }));
  return { ...nested, steps };
}

// ---------------------------------------------------------------------------------------------
// Opening scenarios. Collapsed cards build their step rows (and matrix) on first open.
// ---------------------------------------------------------------------------------------------

/** Opens and closes every collapsed card at once, so every card has built its matrix. */
function buildEveryScenario(page) {
  return page.evaluate(() => {
    for (const head of document.querySelectorAll('.card.collapsed .card-head')) {
      head.click();
      head.click();
    }
  });
}

/** Opens every collapsed card and waits until every animation on the page has finished. */
async function openEveryScenario(page) {
  await page.evaluate(() => {
    for (const head of document.querySelectorAll('.card.collapsed .card-head')) head.click();
  });
  await settlePageAnimations(page);
}

/** Waits for every running animation on the page; a cancelled one counts as settled. */
function settlePageAnimations(page) {
  return page.evaluate(() =>
    Promise.all(document.getAnimations().map((animation) => animation.finished.catch(() => {}))),
  );
}

/** The step row (`.step-entry`) that contains `locator`. */
const stepRowOf = (locator) => locator.locator('xpath=ancestor::*[contains(@class,"step-entry")][1]');

// ---------------------------------------------------------------------------------------------
// Assertions shared by more than one spec.
// ---------------------------------------------------------------------------------------------

/**
 * Step notes in the matrix sit right under their title (same left edge within 1px, 1-5px below),
 * and the step's timing background covers the whole note but stops before the first lane.
 */
async function expectNotesAlignedWithTitles(page) {
  const notes = await noteOffsetsFromTitles(page);
  expect(notes.length, 'the sample includes step notes').toBeGreaterThan(0);
  for (const note of notes) {
    expectNear(note.left, 0, { under: 1 }, 'a note starts where its title starts');
    expect(note.gap, 'a note sits a small gap below its title').toBeGreaterThanOrEqual(1);
    expect(note.gap, 'a note sits a small gap below its title').toBeLessThanOrEqual(5);
  }
  const rows = await timingBackgroundsBesideNotes(page);
  expect(rows.length, 'some visible step rows have notes').toBeGreaterThan(0);
  for (const { step, track, notes: box, cellLeft } of rows) {
    expect(track.top, `the timing background of ${step} starts above its notes`).toBeLessThanOrEqual(box.top);
    expect(track.bottom, `the timing background of ${step} ends below its notes`).toBeGreaterThanOrEqual(box.bottom);
    if (cellLeft !== undefined) {
      expect(track.right, `the timing background of ${step} stops before the matrix`).toBeLessThanOrEqual(
        cellLeft + 0.1,
      );
    }
  }
}

module.exports = {
  MATRIX_VIEWPORT,
  WIDE_VIEWPORT,
  SAMPLE,
  SOURCE_URLS,
  NESTED_PREREQUISITES,
  scenarioNamed,
  hasResources,
  effectsOf,
  onlyScenario,
  failureFixture,
  crowdedFixture,
  sourceLinkFixture,
  threeInputFixture,
  producerEffectFixture,
  differingTitleSnapshotFixture,
  repeatedReadFixture,
  customActionFixture,
  laterConsumptionFixture,
  withScenarios,
  nestedDependencyScenario,
  longChainScenario,
  buildEveryScenario,
  openEveryScenario,
  settlePageAnimations,
  stepRowOf,
  expectNotesAlignedWithTitles,
};
