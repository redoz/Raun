// Hand-made scenarios for report tests, for shapes the sample run does not produce on demand
// (nested branches, untaken arms, value merges, queued joins, notes and attachments).
//
// Every step is a copy of a real step from the sample, so it carries every field the report reads;
// the builder then replaces the fields a test cares about and empties all evidence. A step's id is
// `flow-<index>`, so a test can find its row as `[data-step="flow-3"]`.

// The sample scenario whose shape (fields, tags, class) the hand-made scenarios borrow.
const TEMPLATE_SCENARIO = 'customer books with parallel arrange';

function templateScenario(sample) {
  const scenario = sample.scenarios.find((candidate) => candidate.displayName === TEMPLATE_SCENARIO);
  if (!scenario) throw new Error(`The sample has no scenario named "${TEMPLATE_SCENARIO}".`);
  return scenario;
}

/** The step id the builder gives the step at `index`. */
const stepId = (index) => `flow-${index}`;

/** A guard: the step runs inside arm `arm` (0-based) of the condition evaluated by step `conditionIndex`. */
const inArm = (conditionIndex, arm) => ({ conditionIndex, arm });

/** Step fields for a step that was skipped because the branch arm `arm` (its source label) was not taken. */
const notTaken = (arm) => ({ status: 'skipped', skipReason: `not taken: ${arm}` });

/**
 * A step built on a real passed step of the sample.
 *
 *   index       The step's position; also its id, `flow-<index>`.
 *   name        Display name and title message.
 *   startMs     When it started, in milliseconds from the start of the scenario.
 *   durationMs  How long it ran. 0 for a step that never ran.
 *   after       Indexes of the steps it depends on (its prerequisites).
 *   inside      The branch arms it runs inside, outermost first, as inArm(...) guards.
 *   arms        Only for a condition step: the source label of each arm it chooses between,
 *               for example ['if', 'else'] or ['case Eligible', 'default'].
 *   ...fields   Any other step field to set as is (status, skipReason, logs, notes, attachments,
 *               phase, isValueMerge, isBranchBinding, exception, ...).
 */
function buildStep(
  sample,
  { index, name, startMs = 0, durationMs = 0, after = [], inside = [], arms = null, ...fields },
) {
  const template = templateScenario(sample).steps.find((step) => !step.isLifecycle);
  return {
    ...template,
    index,
    stepId: stepId(index),
    displayName: name,
    titleMessage: { text: name, parts: [{ text: name }] },
    offsetMs: startMs,
    durationMs,
    dependsOn: after,
    guards: inside,
    arms,
    logs: [],
    logMessages: [],
    notes: [],
    noteMessages: [],
    effects: [],
    attachments: [],
    ...fields,
  };
}

/**
 * A scenario of hand-made steps, with no resources or links.
 *
 *   scenarioId   Defaults to 'flow'.
 *   displayName  The card title. Defaults to 'Nested booking flow'.
 *   durationMs   Length of the shared timing axis. Defaults to 1000, so a step starting at
 *                300 ms sits 30% along the axis.
 *   steps        Options for buildStep, one per step, in registration order.
 */
function buildScenario(sample, { scenarioId = 'flow', displayName = 'Nested booking flow', durationMs = 1000, steps }) {
  return {
    ...templateScenario(sample),
    scenarioId,
    displayName,
    durationMs,
    resources: [],
    links: [],
    steps: steps.map((options) => buildStep(sample, options)),
  };
}

/** The sample's report model with `scenario` as its only scenario. */
const reportWith = (sample, scenario) => ({ ...sample, scenarios: [scenario] });

module.exports = { buildStep, buildScenario, reportWith, inArm, notTaken, stepId };
