// Hand-made scenarios for report tests, for shapes the sample run does not produce on demand
// (nested branches, untaken arms, value merges, queued joins, notes and attachments).
//
// Every step is a copy of a real step from the sample, so it carries every field the report reads;
// the builder then replaces the fields a test cares about and empties all evidence. A step's id is
// `flow-<index>`, so a test can find its row as `[data-step="flow-3"]`.
import { SAMPLE, scenarioNamed } from './sample-scenarios.ts';
import type { Guard, ReportModel, ReportScenario, ReportStep } from './report-model.ts';

/** The sample scenario whose shape (fields, tags, class) the hand-made scenarios borrow. */
const templateScenario = (sample: ReportModel): ReportScenario => scenarioNamed(sample, SAMPLE.parallelArrange);

/** A guard: the step runs inside arm `arm` (0-based) of the condition evaluated by step `conditionIndex`. */
export const inArm = (conditionIndex: number, arm: number): Guard => ({ conditionIndex, arm });

/** Step fields for a step that did not run because the branch arm `arm` (its source label) was not taken. */
export const notTaken = (arm: string): Partial<ReportStep> => ({
  status: 'not-taken',
  skipReason: `not taken: ${arm}`,
});

export interface StepOptions extends Partial<ReportStep> {
  /** The step's position; also its id, `flow-<index>`. */
  index: number;
  /** Display name and title message. */
  name: string;
  /** When it started, in milliseconds from the start of the scenario. Default 0. */
  startMs?: number;
  /** How long it ran. Default 0, for a step that never ran. */
  durationMs?: number;
  /** Indexes of the steps it depends on (its prerequisites). */
  after?: number[];
  /** The branch arms it runs inside, outermost first, as inArm(...) guards. */
  inside?: Guard[];
  /**
   * Only for a condition step: the source label of each arm it chooses between, for example
   * ['if', 'else'] or ['case Eligible', 'default']. Left out for any other step.
   */
  arms?: string[];
}

/**
 * A step built on a real passed step of the sample. Any other ReportStep field in `options`
 * (status, skipReason, logs, notes, attachments, phase, isValueMerge, exception, ...) is set as is.
 */
export function buildStep(sample: ReportModel, options: StepOptions): ReportStep {
  const { index, name, startMs = 0, durationMs = 0, after = [], inside = [], arms, ...fields } = options;
  const template = templateScenario(sample).steps.find((step) => !step.isLifecycle);
  if (!template) throw new Error(`'${SAMPLE.parallelArrange}' has no ordinary step to copy`);
  return {
    ...template,
    index,
    stepId: `flow-${index}`,
    displayName: name,
    titleMessage: { text: name, parts: [{ text: name, resourceId: null, data: null, dataTruncated: false }] },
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

export interface ScenarioOptions {
  /** Defaults to 'flow'. */
  scenarioId?: string;
  /** The card title. Defaults to 'Nested booking flow'. */
  displayName?: string;
  /**
   * Length of the shared timing axis. Defaults to 1000, so a step starting at 300 ms sits 30%
   * along the axis.
   */
  durationMs?: number;
  /** One step per entry, in registration order. */
  steps: StepOptions[];
}

/** A scenario of hand-made steps, with no resources or links. */
export function buildScenario(sample: ReportModel, options: ScenarioOptions): ReportScenario {
  const { scenarioId = 'flow', displayName = 'Nested booking flow', durationMs = 1000, steps } = options;
  return {
    ...templateScenario(sample),
    scenarioId,
    displayName,
    durationMs,
    resources: [],
    links: [],
    steps: steps.map((step) => buildStep(sample, step)),
  };
}

/** The sample's report model with `scenario` as its only scenario. */
export const reportWith = (sample: ReportModel, scenario: ReportScenario): ReportModel => ({
  ...sample,
  scenarios: [scenario],
});
