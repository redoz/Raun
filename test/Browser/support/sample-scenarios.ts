// The scenarios of the AppointmentTests sample that the checks rely on, and how to find one.
//
// The sample report is real data, so a renamed or removed scenario must fail loudly where it is
// looked up, not leave a check with nothing to look at.
import type { ReportModel, ReportScenario } from './report-model.ts';

/** Scenarios of the sample, by display name. */
export const SAMPLE = {
  // Patient edits, relationships between resources, step notes and logs: the richest matrix.
  travelReminder: 'out-of-town patients get a travel reminder',
  // One patient seen as a registry row, a domain object and a string key.
  registryBooking: 'registered patient books by ID',
  // Five resources: the busiest card, and the base of the failure and crowded fixtures.
  reschedule: 'patient reschedules to a later slot',
  bulkImport: 'bulk user import',
  // Three "Given user …" steps fan in to one import step: a merge guide over several sources.
  bulkImportLinq: 'bulk user import via LINQ',
  // Steps that fork and join through named prerequisites; also the shape hand-made scenarios borrow.
  parallelArrange: 'customer books with parallel arrange',
  // Real if/switch arms in the scenario source.
  priorityBooking: 'priority patients get an urgent appointment',
  bookingOutcomes: 'a booking either lands, waits, or is refused',
  // Two more runs of the conditional booking: the booking waits, or the patient declines to.
  waitlisted: 'a patient whose booking waits is put on the waitlist',
  declinesWaitlist: 'a patient can decline the waitlist',
} as const;

/** The scenario of `model` titled exactly `displayName`; throws when there is none. */
export function scenarioNamed(model: ReportModel, displayName: string): ReportScenario {
  const scenario = model.scenarios.find((candidate) => candidate.displayName === displayName);
  if (!scenario) throw new Error(`The sample has no scenario named '${displayName}'`);
  return scenario;
}
