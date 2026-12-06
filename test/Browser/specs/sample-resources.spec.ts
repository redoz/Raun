// What the AppointmentTests sample must demonstrate about resources, checked on its report model
// alone (no browser). The resource matrix specs render this model, so a sample that stops
// recording one of these would quietly hollow them out; and each check is also a behaviour of
// Raun's resource tracking that only a real run can show.
import { test, expect } from '../support/fixtures.ts';
import { SAMPLE, scenarioNamed } from '../support/sample-scenarios.ts';
import { defined, effectsOf } from '../support/resource-matrix.ts';
import type { ReportEffect, ReportModel, ReportResource, ReportScenario, ReportStep } from '../support/report-model.ts';

/** The captured snapshot of `effect` as an object; empty when it captured none. */
const parsed = (effect: ReportEffect): Record<string, unknown> =>
  // Trust boundary: the snapshot is JSON that Raun serialized from a resource object.
  effect.data ? (JSON.parse(effect.data) as Record<string, unknown>) : {};
const stepWithAction = (scenario: ReportScenario, actionName: string): ReportStep =>
  defined(
    scenario.steps.find((step) => step.effects.some((effect) => effect.actionName === actionName)),
    `a step of '${scenario.displayName}' with a ${actionName} effect`,
  );

test('the sample includes the travel reminder scenario the matrix checks use', ({ sample }) => {
  expect(sample.scenarios.some((scenario) => scenario.displayName === SAMPLE.travelReminder)).toBe(true);
});

test('domain actions record the effect their semantics imply', ({ sample }) => {
  const effects = sample.scenarios.flatMap(effectsOf);
  const expected: [string, string][] = [
    ['Register', 'Create'],
    ['Hold', 'Update'],
    ['Reserve', 'Update'],
    ['Booked', 'Create'],
    ['Rescheduled', 'Create'],
    ['Cancel', 'Delete'],
  ];
  for (const [action, effect] of expected) {
    expect(
      effects.some((candidate) => candidate.actionName === action && candidate.effect === effect),
      `the sample demonstrates ${action} with ${effect} semantics`,
    ).toBe(true);
  }
});

test('a reservation is one named Update of its slot', ({ sample }) => {
  const steps = sample.scenarios.flatMap((scenario) => scenario.steps);
  const reserving = steps.filter((step) => step.effects.some((effect) => effect.actionName === 'Reserve'));
  expect(reserving.length, 'the sample reserves slots').toBeGreaterThan(0);
  for (const step of reserving) {
    for (const slot of step.effects.filter((effect) => effect.actionName === 'Reserve')) {
      const reservations = step.effects.filter(
        (effect) => effect.resourceId === slot.resourceId && effect.actionName === 'Reserve',
      );
      expect(reservations, 'the reservation records one named Update').toHaveLength(1);
      expect(slot.effect, 'Reserve changes the slot with exclusive access').toBe('Update');
    }
  }
});

test('every booking links its patient and its reserved slot', ({ sample }) => {
  const bookings = sample.scenarios.flatMap((scenario) =>
    effectsOf(scenario)
      .filter((effect) => effect.actionName === 'Booked')
      .map((booked) => ({ scenario, booked })),
  );
  expect(bookings.length, 'the sample books appointments').toBeGreaterThan(0);
  for (const { scenario, booked } of bookings) {
    const linksTo = (role: string) =>
      scenario.links.some(
        (link) => link.sourceId === booked.resourceId && link.role === role && link.targetType === role,
      );
    expect(linksTo('Patient'), 'Booked retains the patient link').toBe(true);
    expect(linksTo('Slot'), 'Booked links its reserved slot').toBe(true);
  }
});

// The registry booking meets one patient three ways: a registry row (FullName), a domain object
// (Name), and the opaque string key pat-42. Raun must resolve all three to one resource.
const registry = (sample: ReportModel): ReportScenario => scenarioNamed(sample, SAMPLE.registryBooking);
const patientOf = (scenario: ReportScenario): ReportResource =>
  defined(
    scenario.resources.find((resource) => resource.type === 'Patient'),
    `a Patient resource in '${scenario.displayName}'`,
  );

test('a patient booked by registry ID is one canonical resource, whatever form it was seen in', ({ sample }) => {
  const scenario = registry(sample);
  const patients = scenario.resources.filter((resource) => resource.type === 'Patient');
  expect(patients, 'registry row, domain patient and string key share one canonical resource').toHaveLength(1);
  expect(patients[0]?.key).toBe('pat-42');
  expect(
    scenario.resources.some((resource) => resource.type === 'RegistryPatient'),
    'the external row does not create a separate identity',
  ).toBe(false);
});

test('a patient booked by registry ID keeps the snapshot of each representation it was captured in', ({ sample }) => {
  const scenario = registry(sample);
  const patientId = patientOf(scenario).id;
  const effects = effectsOf(scenario).filter((effect) => effect.resourceId === patientId);
  expect(
    effects.some((effect) => effect.data && parsed(effect).FullName === 'Jane'),
    'the original registry representation is captured',
  ).toBe(true);
  expect(
    effects.some((effect) => effect.data && parsed(effect).Name === 'Jane'),
    'the domain representation keeps its own evidence',
  ).toBe(true);
});

test('booking by registry key reads the patient by its earlier name, without borrowing a snapshot', ({ sample }) => {
  const scenario = registry(sample);
  const patientId = patientOf(scenario).id;
  const bookById = stepWithAction(scenario, 'Booked');
  const keyReference = defined(
    bookById.effects.find((effect) => effect.resourceId === patientId),
    'an effect on the patient in the booking step',
  );
  expect(keyReference.effect).toBe('Read');
  expect(keyReference.label).toBe('Jane');
  expect(keyReference.data, 'a typed relationship through a string key does not borrow the registry snapshot').toBe(
    null,
  );
  expect(bookById.displayName, 'booking by key resolves the earlier readable name').toContain('Jane');
  const booking = defined(
    bookById.effects.find((effect) => effect.actionName === 'Booked'),
    'a Booked effect',
  );
  expect(
    scenario.links.some(
      (link) => link.sourceId === booking.resourceId && link.targetId === patientId && link.role === 'Patient',
    ),
  ).toBe(true);
});

test('the registry booking titles mark each resource mention as a reference to that resource', ({ sample }) => {
  const scenario = registry(sample);
  const patientId = patientOf(scenario).id;
  const slotId = defined(
    scenario.resources.find((resource) => resource.type === 'Slot'),
    'a Slot resource',
  ).id;
  const slotCreated = defined(
    scenario.steps.find((step) => step.effects.some((effect) => effect.type === 'Slot' && effect.effect === 'Create')),
    'a step that creates the slot',
  );
  const mentions: [ReportStep, [string, string | null][]][] = [
    [
      stepWithAction(scenario, 'Register'),
      [
        ['Jane', patientId],
        ['pat-42', patientId],
      ],
    ],
    [stepWithAction(scenario, 'Approve'), [['Jane', patientId]]],
    [slotCreated, [['slot 01', slotId]]],
    [
      stepWithAction(scenario, 'Booked'),
      [
        ['Jane', patientId],
        ['slot 01', slotId],
      ],
    ],
  ];
  for (const [step, references] of mentions) {
    for (const [text, resourceId] of references) {
      expect(
        step.titleMessage?.parts?.some((part) => part.text === text && part.resourceId === resourceId),
        `title text ${text} is a reference to the correct resource in ${step.displayName}`,
      ).toBe(true);
    }
  }
});

test('a key-only audit of the registry patient reuses the patient name without a borrowed snapshot', ({ sample }) => {
  const scenario = registry(sample);
  const patientId = patientOf(scenario).id;
  const audit = stepWithAction(scenario, 'Audited');
  expect(audit.displayName, 'a key-only generated title reuses the patient name').toContain('Jane');
  expect(
    audit.effects.some((effect) => effect.resourceId === patientId && effect.label === 'Jane' && effect.data == null),
    'key-only effects have names without borrowed snapshots',
  ).toBe(true);
  expect(effectsOf(scenario).some((effect) => effect.actionName === 'Approve' && effect.effect === 'Update')).toBe(
    true,
  );
});

test('step titles format optional arguments and member paths', ({ sample }) => {
  const titles = sample.scenarios.flatMap((scenario) => scenario.steps).map((step) => step.displayName);
  expect(titles, 'an omitted optional city selects the shorter title').toContain('Given patient Jane exists');
  expect(titles, 'a supplied optional city selects the more specific title').toContain(
    'Given patient Jane exists in Oslo',
  );
  expect(titles, 'resource-valued member paths keep the readable patient and slot labels').toContain(
    'Then Jane has an appointment in slot 01',
  );
  expect(titles, 'scalar member formatting remains available for ordinary values').toContain(
    'Then the import should contain 2 users (actual 02)',
  );
});

// Three runs of one conditional booking: the patient's choice picks one of three Then outcomes.
// Only the booking that lands may reserve a slot, create an appointment and record lineage.
const LANDS = { scenario: SAMPLE.bookingOutcomes, outcome: 'Then Ada has an appointment in slot 01' };
const WAITS = {
  scenario: SAMPLE.waitlisted,
  outcome: 'Then Wren is 3 on the waitlist',
};
const DECLINES = {
  scenario: SAMPLE.declinesWaitlist,
  outcome: 'Then Wren is told the patient declined the waitlist',
};

for (const { scenario: name, outcome } of [LANDS, WAITS, DECLINES]) {
  test(`conditional booking: '${name}' takes only its own outcome`, ({ sample }) => {
    const scenario = scenarioNamed(sample, name);
    const assertions = scenario.steps.filter((step) => step.phase === 'Then' && !step.isLifecycle);
    expect(
      assertions.filter((step) => step.status === 'passed').map((step) => step.displayName),
      'the patient choice selects its expected business outcome',
    ).toEqual([outcome]);
    expect(
      assertions.filter((step) => step.status === 'not-taken'),
      'the other two business outcomes are not taken',
    ).toHaveLength(2);
  });
}

/** The step of a conditional booking that tries to book, and the appointments it created. */
function bookingAttempt(scenario: ReportScenario): { attempt: ReportStep; created: ReportEffect[] } {
  const attempt = defined(
    scenario.steps.find((step) => step.displayName.startsWith('When trying to book')),
    `a 'When trying to book' step in '${scenario.displayName}'`,
  );
  const created = attempt.effects.filter((effect) => effect.type === 'Appointment' && effect.effect === 'Create');
  return { attempt, created };
}

test(`conditional booking: '${LANDS.scenario}' books, reserves and links`, ({ sample }) => {
  const scenario = scenarioNamed(sample, LANDS.scenario);
  const { attempt, created } = bookingAttempt(scenario);
  expect(created, 'the successful conditional booking creates an appointment').toHaveLength(1);
  expect(
    attempt.effects.filter((effect) => effect.actionName === 'Reserve'),
    'the successful booking reserves its slot',
  ).toHaveLength(1);
  expect(scenario.links, 'the successful conditional booking records lineage').toHaveLength(2);
  const appointment = defined(created[0], 'the created appointment');
  expect(appointment.actionName, 'conditional booking uses the same domain action as direct booking').toBe('Booked');
  for (const type of ['Patient', 'Slot']) {
    const target = defined(
      scenario.resources.find((resource) => resource.type === type),
      `a ${type} resource`,
    );
    expect(
      scenario.links.some(
        (link) => link.sourceId === appointment.resourceId && link.targetId === target.id && link.role === type,
      ),
      `conditional booking records the correct ${type} endpoint`,
    ).toBe(true);
  }
});

for (const { scenario: name } of [WAITS, DECLINES]) {
  test(`conditional booking: '${name}' leaves no booking behind`, ({ sample }) => {
    const scenario = scenarioNamed(sample, name);
    const { attempt, created } = bookingAttempt(scenario);
    expect(created, 'only successful conditional booking creates an appointment').toHaveLength(0);
    expect(
      attempt.effects.filter((effect) => effect.actionName === 'Reserve'),
      'waitlisted and refused bookings do not reserve a slot',
    ).toHaveLength(0);
    expect(scenario.links, 'only successful conditional booking records lineage').toHaveLength(0);
  });
}
