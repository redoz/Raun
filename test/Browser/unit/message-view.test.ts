// Unit tests for how the report shows step messages: resource references inside step titles, notes
// and logs, the resource hover card with its captured snapshot, step evidence (logs and
// attachments) and lifecycle rows.
//
// The code under test is the report template's own JavaScript. `loadTemplateSlices` (support/
// report-template.ts) runs the slices listed in MESSAGE_VIEW_SLICES against the fake DOM in
// support/fake-dom.ts; the globals listed in messageViewGlobals stand in for the parts of the report
// those slices call but do not define. Two tests instead run the whole report script on a fake page.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { setTimeout as delay } from 'node:timers/promises';
import type vm from 'node:vm';
import { FakeDocument, el, queryOne, svgEl, textOf, type FakeElement } from './support/fake-dom.ts';
import { evaluateIn, loadTemplateSlices, runWholeReportScript, template } from './support/report-template.ts';
import type {
  ReportEffect,
  ReportMessage,
  ReportMessagePart,
  ReportModel,
  ReportResource,
  ReportScenario,
  ReportStep,
} from '../support/report-model.ts';

// The template code these tests run, in this order.
const MESSAGE_VIEW_SLICES = [
  // The report's own `esc`, so the test can compare it with an independent escape below.
  { from: '    const esc =', to: '    const el =' },
  // Sequence counters for element ids, scenario expansion state, view preferences and `shortName`.
  { from: '    let messageInspectorSequence = 0;', to: 'function stepNotesHtml' },
  // Typed messages: messageHtml, the hover card, snapshot formatting.
  { from: 'function messageHtml', to: 'function attSize' },
  // The report views: notes, coverage, the run header, the tests list and the step titles.
  { from: 'function stepNotesHtml', to: 'function renderAll' },
  // Key colours for resource labels.
  { from: 'function keyColor', to: 'function messageHtml' },
  // Opening and closing a step's evidence.
  { from: 'function transitionStep', to: 'function installScenarioMatrix' },
  // Attachments and the step list itself (fillScenarioDrill) up to the end of the script.
  { from: 'function attSize', to: '  </script>' },
];

/**
 * A step as reports written before typed messages carried it: no titleMessage or noteMessages, only
 * the plain `notes` strings. The current model always has them; one test keeps this shape on purpose
 * to check the report still reads such steps.
 */
type LegacyStep = Omit<ReportStep, 'titleMessage' | 'noteMessages'> & {
  titleMessage?: undefined;
  noteMessages?: undefined;
};

/** A scenario as fillScenarioDrill reads it; its steps may include a legacy step. */
type DrillScenario = Omit<ReportScenario, 'steps'> & { steps: readonly (ReportStep | LegacyStep)[] };

/** The clipboard the report writes to through `navigator.clipboard.writeText`. */
interface ClipboardHolder {
  clipboard: { writeText(value: string): Promise<unknown> };
}

/**
 * What these tests use from the slices, as the template's untyped JavaScript defines it (see
 * support/report-template.ts). Nothing checks this against the template; a test that calls a
 * function the template no longer has fails at the call.
 */
interface MessageViewScript {
  /** The HTML for a typed message; parts that name one of `scenario`'s resources become buttons. */
  messageHtml(message: ReportMessage, scenario: Pick<ReportScenario, 'resources'>): string;
  /** Fills an empty drill with a scenario's step list, and returns the drill. */
  fillScenarioDrill(drill: FakeElement, scenario: DrillScenario): FakeElement;
  /** A captured snapshot as the hover card shows it, or (keepTrackingIds) as it is copied. */
  formatResourceSnapshot(value: string, keepTrackingIds?: boolean): string;
  /** The browser's `navigator`; a test replaces it to record clipboard writes. */
  navigator?: ClipboardHolder;
  exposed: { esc(value: unknown): string };
}

const BROWSER_LAYOUT = {
  // Layout never changes in the fake, so observing it does nothing.
  ResizeObserver: class {
    observe(): void {
      // Nothing to observe.
    }
    disconnect(): void {
      // Nothing to stop.
    }
  },
};

const document = new FakeDocument();

/** The browser and report globals that the slices use but do not define. */
function messageViewGlobals(): object {
  return {
    ...BROWSER_LAYOUT,
    document,
    el,
    svgEl,
    window: { addEventListener: () => undefined, matchMedia: () => ({ matches: true }) },
    setTimeout,
    clearTimeout,
    getComputedStyle: () => ({ getPropertyValue: () => '' }),
    Blob,
    // Report functions and constants defined outside the slices, replaced by neutral values.
    typeColor: () => '',
    typeSlot: () => 0,
    hashOf: () => 1,
    catVar: () => '',
    KEY_SLOTS: 7,
    fmtMs: (ms: unknown) => `${Number(ms).toFixed(1)} ms`,
    fmtDur: (ms: number) => `${ms} ms`,
    RESOURCE_LINE: /^(\+[\d.]+s )?\[resource\] (\w+) ([^:\s]+):(.*)$/,
  };
}

// Trust boundary: the context holds what the untyped template code defined; MessageViewScript says
// what these tests expect there.
const reportScript = loadTemplateSlices({
  globals: messageViewGlobals(),
  slices: MESSAGE_VIEW_SLICES,
  expose: ['esc'],
}) as MessageViewScript;

/** An escape written independently of the report's, to check what the report emits. */
function escapeHtml(value: string): string {
  return value
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

// ---- test data ----

/** One resource whose key holds every character that needs escaping. */
const RESOURCE: ReportResource & { id: string } = {
  id: 'r0-0',
  type: 'Seed',
  qualifiedType: 'Ns.Seed',
  key: 'key:/"<&',
  events: [],
};
const RESOURCE_CONTROL = '[data-message-resource]';

/** A scenario with RESOURCE and no steps; `drill` adds the steps. */
const SCENARIO: ReportScenario = {
  scenarioId: 'scenario',
  displayName: 'scenario',
  classDisplayName: null,
  methodName: 'N.C.Scenario',
  startedAtUtc: '2026-10-13T00:00:00Z',
  durationMs: 1,
  status: 'passed',
  steps: [],
  resources: [RESOURCE],
  links: [],
  uses: [],
  waitedMs: 0,
  waitedFor: null,
};

/** One part of a typed message; it names a resource when `resourceId` is given. */
function part(text: string, resourceId?: string, data?: string): ReportMessagePart {
  return { text, resourceId, data };
}

/** A typed message made of `parts`; its text is theirs, joined. */
function message(...parts: ReportMessagePart[]): ReportMessage {
  return { text: parts.map((each) => each.text).join(''), parts };
}

/** A typed message that is one part naming RESOURCE, with truncated captured data containing markup. */
function resourceMessage(text: string): ReportMessage {
  return message({ ...part(text, RESOURCE.id, '<script>\nold'), dataTruncated: true });
}

/** A message that is one part naming RESOURCE with the given captured data. */
function resourceMessageWithData(text: string, data: string): ReportMessage {
  return message(part(text, RESOURCE.id, data));
}

/** A resource effect of the step on `resource`. */
function effectOn(resource: ReportResource, fields: Partial<ReportEffect> = {}): ReportEffect {
  const { id, type, key } = resource;
  return { effect: 'Read', resourceId: id, type, key, offsetMs: 0, data: null, ...fields };
}

/** A passed Then step whose title, one note and one log are all `title` (none when null). */
function stepWith(stepId: string, title: ReportMessage | null): ReportStep {
  const messages = title ? [title] : [];
  const texts = messages.map((each) => each.text);
  return {
    stepId,
    index: 0,
    label: '1',
    phase: 'Then',
    status: 'passed',
    displayName: 'Then Seed:key',
    titleMessage: title,
    noteMessages: messages,
    notes: texts,
    logMessages: messages,
    offsetMs: 0,
    durationMs: 1,
    lane: 0,
    dependsOn: [],
    groupId: null,
    effects: [],
    exception: null,
    skipReason: null,
    traceId: null,
    spanId: null,
    attachments: [],
  };
}

/** A passed step with no title message, notes, logs or resource effects. */
function stepWithoutEvidence(stepId: string, fields: Partial<ReportStep> = {}): ReportStep {
  return { ...stepWith(stepId, null), ...fields };
}

/** A lifecycle step (setup or teardown) without a title message. */
function lifecycleStep(stepId: string, fields: Partial<ReportStep>): ReportStep {
  return { ...stepWith(stepId, null), isLifecycle: true, ...fields };
}

/**
 * Builds the step list for SCENARIO with these steps (`scenario` overrides other scenario fields)
 * and puts it on the page in place of the previous one, as the only content of document.body. So
 * clicks inside it bubble on to the report's document listeners, as they do in the browser.
 */
function drill(steps: readonly (ReportStep | LegacyStep)[], scenario: Partial<ReportScenario> = {}): FakeElement {
  const view = reportScript.fillScenarioDrill(el('div', 'drill scenario-drill'), { ...SCENARIO, ...scenario, steps });
  document.body.replaceChildren(view);
  return view;
}

const isOpen = (entry: FakeElement): boolean => entry.classList.contains('open');
const isHighlighted = (entry: FakeElement): boolean => entry.classList.contains('res-hit');

/** The user presses Escape while focus is on `target` (the report listens on the document). */
function pressEscape(target: FakeElement): void {
  document.dispatch('keydown', { target, key: 'Escape' });
}

/** The user clicks somewhere outside the report's controls. */
function clickOutside(): void {
  document.dispatch('click', { target: el('div') });
}

/** Replaces the clipboard with one that records what is written, and returns that record. */
function recordClipboard(): string[] {
  const copied: string[] = [];
  reportScript.navigator = {
    clipboard: {
      writeText: (value) => {
        copied.push(value);
        return Promise.resolve();
      },
    },
  };
  return copied;
}

/** Lets the clipboard's pending writes finish. */
const clipboardWritten = (): Promise<void> => new Promise((resolve) => setImmediate(resolve));

/** The last text written to the clipboard. */
function lastCopied(copied: string[]): string {
  const last = copied.at(-1);
  if (last === undefined) throw new Error('Nothing was copied.');
  return last;
}

/** Parses JSON that must be an object, such as a resource snapshot. */
function parseObject(json: string): Record<string, unknown> {
  const value: unknown = JSON.parse(json);
  if (typeof value !== 'object' || value === null) throw new Error(`Not a JSON object: ${json}`);
  // A non-null object parsed from JSON is a plain object: its keys are strings.
  return value as Record<string, unknown>;
}

/** Globals for running the WHOLE report script: a page plus the browser APIs the script touches. */
function wholeReportGlobals(page: FakeDocument): object {
  return {
    ...BROWSER_LAYOUT,
    requestAnimationFrame() {
      // Frames never come in the fake.
    },
    document: page,
    window: { addEventListener: () => undefined, matchMedia: () => ({ matches: true }) },
    location: { search: '?theme=light' },
    URLSearchParams,
    getComputedStyle: () => ({ getPropertyValue: () => '' }),
    Blob,
    CSS: { escape: (value: string) => value },
  };
}

interface OpenedReport {
  reportElement: FakeElement;
  context: vm.Context;
}

/**
 * Loads a report page whose model holds `scenarios` and runs the whole report script on it, the
 * way a browser opens a report file. Returns the #report element and the script's context.
 */
function openReportWith(scenarios: ReportScenario[]): OpenedReport {
  const page = new FakeDocument();
  const reportElement = el('div');
  reportElement.id = 'report';
  const summary = el('div');
  summary.id = 'run-summary';
  const modelElement = el('script');
  modelElement.id = 'model';
  const model: ReportModel = {
    summary: { passed: 1, failed: 0, skipped: 0, totalMs: 1 },
    generatedAtUtc: '2026-10-13T00:00:00Z',
    scenarios,
  };
  modelElement.textContent = JSON.stringify(model);
  page.body.append(reportElement, summary, modelElement);
  const context = runWholeReportScript(wholeReportGlobals(page));
  return { reportElement, context };
}

// ---- resource references in messages ----

test('resource parts keep escaped text and accessible canonical identity without a popup', () => {
  for (const text of ['Seed:key', 'key', '<preview>']) {
    const html = reportScript.messageHtml(resourceMessage(text), SCENARIO);
    assert.match(html, /data-message-resource="r0-0"/);
    assert.ok(html.includes(escapeHtml(RESOURCE.qualifiedType ?? '')));
    assert.ok(html.includes(escapeHtml(RESOURCE.key)));
    assert.ok(html.includes(escapeHtml(text)));
    assert.equal(html.includes('<script>'), false);
    assert.equal(html.includes('resource-inspector'), false);
  }
});

test('identity-only references are clickable but unknown identities and resource-looking prose remain plain', () => {
  const identityOnly = reportScript.messageHtml(message(part('key', RESOURCE.id)), SCENARIO);
  assert.match(identityOnly, /data-message-resource="r0-0"/);
  assert.equal(reportScript.messageHtml(message(part('Seed:key')), SCENARIO), 'Seed:key');
  const unknownId = message(part('Seed:key', 'missing'));
  assert.equal(reportScript.messageHtml(unknownId, SCENARIO), 'Seed:key');
});

test('all three message surfaces render structured parts in the real drill builder', () => {
  const typed = resourceMessage('<preview>');
  // The legacy string fields say 'old'; the typed messages must win on every surface.
  const step = { ...stepWith('s', typed), displayName: 'old', notes: ['old'] };
  const view = drill([step]);
  assert.equal((view.innerHTML.match(/data-message-resource="r0-0"/g) ?? []).length, 3);
  assert.equal(view.innerHTML.includes('>old<'), false);
});

test('resource selection preserves the same step body, expansion and scroll', () => {
  const view = drill([stepWith('s', resourceMessage('Seed:key'))]);
  view.scrollTop = 123;
  const entry = queryOne(view, '.step-entry');
  const body = entry.querySelector('.step-body');
  const reference = queryOne(entry, RESOURCE_CONTROL);

  reference.dispatch('click');
  assert.equal(isHighlighted(entry), true);
  assert.equal(isOpen(entry), false);
  assert.equal(view.scrollTop, 123);
  assert.equal(body, entry.querySelector('.step-body'));

  reference.dispatch('click');
  assert.equal(isHighlighted(entry), false);
  assert.equal(body, entry.querySelector('.step-body'));
});

test('equal labels with different opaque IDs never share a highlight', () => {
  const other = { ...RESOURCE, id: 'r0-1' };
  const first = stepWith('first', resourceMessage('key'));
  const second = stepWith('second', message(part('key', other.id)));
  const view = drill([first, second], { resources: [RESOURCE, other] });
  const rows = view.querySelectorAll('.step-entry');

  queryOne(view, '[data-message-resource="r0-0"]').dispatch('click');
  assert.equal(isHighlighted(rows[0]), true);
  assert.equal(isHighlighted(rows[1]), false);

  queryOne(view, '[data-message-resource="r0-1"]').dispatch('click');
  assert.equal(isHighlighted(rows[0]), false);
  assert.equal(isHighlighted(rows[1]), true);
});

test('structured text retains literal order and does not resolve IDs from another scenario', () => {
  const otherScenarioResource = { ...RESOURCE, id: 'r1-0', qualifiedType: 'Other.Seed' };
  const typed = message(
    part('before <'),
    part('id', RESOURCE.id, 'old'),
    part(' between '),
    part('data', RESOURCE.id, 'new'),
    part(' after'),
  );
  assert.match(reportScript.messageHtml(typed, SCENARIO), /before &lt;.*>id<.* between .*>data<.* after/s);
  const plain = reportScript.messageHtml(typed, { resources: [otherScenarioResource] });
  assert.equal(plain, 'before &lt;id between data after');
});

test('resource references in title note and logs select the same usage without scrolling', () => {
  const step = stepWith('s', resourceMessage('key'));
  step.effects = [effectOn(RESOURCE, { offsetMs: 3, data: 'old' })];
  const view = drill([step]);
  const entry = queryOne(view, '.step-entry');
  const references = view.querySelectorAll(RESOURCE_CONTROL);
  assert.equal(references.length, 3);
  assert.equal(view.querySelector('.resource-events'), null);
  for (const reference of references) {
    reference.dispatch('click');
    assert.equal(isHighlighted(entry), true);
    assert.equal(entry.scrolledIntoView, false);
    assert.equal(isOpen(entry), false);
    pressEscape(reference);
    assert.equal(isHighlighted(entry), false);
  }
});

test('legacy strings and known lifecycle regex remain supported without inferring typed prose', () => {
  const legacyStep: LegacyStep = {
    ...stepWith('s', null),
    titleMessage: undefined,
    noteMessages: undefined,
    logMessages: [{ text: '[resource] Read Seed: old' }],
    notes: ['Why <script>'],
  };
  const view = drill([legacyStep], { resources: [] });
  assert.match(view.innerHTML, /class="res-chip"/);
  assert.match(view.innerHTML, /Why &lt;script&gt;/);
  const typedProse = reportScript.messageHtml(message(part('[resource] Read Seed: old')), SCENARIO);
  assert.equal(typedProse, '[resource] Read Seed: old');
  assert.equal(reportScript.exposed.esc('"\' <&>'), '&quot;&#39; &lt;&amp;&gt;');
});

test('retired activity and object graph renderers are removed', () => {
  const retired = ['SHOW_DIAGRAM', 'buildActivityDiagram', 'buildObjectFlow', 'layoutScenario', 'adForkView'];
  for (const symbol of [...retired, 'applySun', '.actdiag{']) assert.equal(template.includes(symbol), false, symbol);
});

test('plain canonical log entries retain the existing known lifecycle regex path and timer', () => {
  const log = message(part('+1.000s '), part('[resource] Read Seed:old'));
  const view = drill([{ ...stepWith('s', resourceMessage('x')), logMessages: [log] }]);
  assert.match(view.innerHTML, /\+1.000s <span class="lg-tag">/);
  assert.match(view.innerHTML, /data-res="Seed:old"/);
});

// ---- the whole report script ----

test('complete report script renders typed messages on first paint in declaration order', () => {
  const scenario = {
    ...SCENARIO,
    scenarioId: 'first',
    methodName: 'N.First',
    displayName: 'First',
    durationMs: 1,
    status: 'passed',
    steps: [stepWith('s', resourceMessage('key'))],
  };
  let opened: OpenedReport | undefined;
  assert.doesNotThrow(() => (opened = openReportWith([scenario])));
  assert.ok(opened);
  const { reportElement, context } = opened;
  const card = queryOne(reportElement, '.card');
  const head = queryOne(card, '.card-head');
  assert.equal(card.classList.contains('collapsed'), true);

  // A collapsed scenario builds its steps when it first opens.
  head.dispatch('click');
  assert.equal(card.classList.contains('collapsed'), false);
  assert.equal(reportElement.querySelectorAll(RESOURCE_CONTROL).length, 3);
  head.dispatch('click');
  assert.equal(card.classList.contains('collapsed'), true);

  assert.equal(evaluateIn(context, 'fmtMs(1.234567)'), '1.2 ms');
  const expander = queryOne(reportElement, '.step-logs-toggle');
  assert.equal(expander.getAttribute('aria-expanded'), 'false');
  expander.dispatch('click');
  assert.equal(expander.getAttribute('aria-expanded'), 'true');
  assert.equal(queryOne(reportElement, '.step-head').getAttribute('aria-expanded'), null);
});

test('scenario and group headings keep compact identifiers alongside the display names', () => {
  const scenario = {
    ...SCENARIO,
    scenarioId: 'metadata',
    methodName: 'Very.Long.Namespace.Scenarios.ReadAppointment',
    classDisplayName: 'Appointments API',
    displayName: 'a patient reads',
    status: 'passed',
    durationMs: 1,
    waitedMs: 59,
    waitedFor: 'Schedule',
    steps: [{ ...stepWith('timed', resourceMessage('key')), offsetMs: 59, durationMs: 3 }],
  };
  const { reportElement } = openReportWith([scenario]);

  const group = queryOne(reportElement, '.tests-class-name');
  assert.match(textOf(group), /Appointments API/);
  assert.equal(textOf(queryOne(group, '.group-type')), 'Very.Long.Namespace.Scenarios');

  const head = queryOne(reportElement, '.card-head');
  const method = queryOne(head, '.scenario-method');
  assert.equal(textOf(method), 'ReadAppointment');
  assert.equal(method.getAttribute('title'), scenario.methodName);
  assert.match(textOf(head), /a patient reads/);
  assert.equal(queryOne(reportElement, '.card-body').querySelector('.mth'), null);

  const wait = head.querySelector('.where');
  assert.ok(wait);
  assert.equal(wait.parentElement, head);
  assert.equal(textOf(wait), 'Queued for Schedule · 59.0 ms');

  head.dispatch('click');
  const timing = queryOne(queryOne(reportElement, '.step-head'), '.dm');
  assert.equal(timing.querySelector('.step-offset'), null);
  assert.match(queryOne(timing, '.step-gantt').title, /^\+59\.0 ms to \+62\.0 ms/);
  assert.equal(textOf(queryOne(timing, '.step-duration')), '3.0 ms');
});

// ---- keyboard and pointer activation ----

test('title resource controls have no interactive ancestor', () => {
  const view = drill([stepWith('s', resourceMessage('key'))]);
  const head = queryOne(view, '.step-head');
  const title = queryOne(head, '.dn');
  for (const button of title.querySelectorAll('button')) {
    assert.equal(button.parentElement?.closest('button,[role="button"],a[href],summary,input,select,textarea'), null);
  }
  assert.equal(head.getAttribute('role'), null);
  assert.equal(head.getAttribute('tabindex'), null);
  const expander = queryOne(head, '.step-logs-toggle');
  assert.equal(expander.tag, 'button');
  assert.equal(expander.closest('.step-head'), head);
  assert.equal(expander.getAttribute('aria-expanded'), 'false');
  assert.equal(expander.getAttribute('aria-controls'), queryOne(view, '[data-evidence-panel="logs"]').id);
});

/** Enter or Space on the logs glyph: the report leaves it to the native click, which toggles the logs. */
function assertLogsGlyphActivatesOnce(entry: FakeElement, key: string): void {
  const expander = entry.querySelector('.step-logs-toggle');
  assert.ok(expander);
  const keydown = expander.dispatch('keydown', { key });
  assert.equal(keydown.defaultPrevented, false);
  assert.equal(isOpen(entry), false);
  // Native button activation synthesizes one click; production must not duplicate it in keydown.
  expander.dispatch('click');
  assert.equal(isOpen(entry), true);
  assert.equal(expander.getAttribute('aria-expanded'), 'true');
  expander.dispatch('click');
  assert.equal(isOpen(entry), false);
  assert.equal(expander.getAttribute('aria-expanded'), 'false');
}

test('native Enter and Space activate only their own resource or evidence glyph once', () => {
  for (const key of ['Enter', ' ']) {
    const entry = queryOne(drill([stepWith('s', resourceMessage('key'))]), '.step-entry');
    const reference = queryOne(entry, RESOURCE_CONTROL);
    const keydown = reference.dispatch('keydown', { key });
    assert.equal(keydown.defaultPrevented, false);
    assert.equal(isHighlighted(entry), false);
    assert.equal(isOpen(entry), false);
    // Native button activation synthesizes one click; production must not duplicate it in keydown.
    reference.dispatch('click');
    assert.equal(isHighlighted(entry), true);
    assert.equal(isOpen(entry), false);
    assertLogsGlyphActivatesOnce(entry, key);
    pressEscape(reference);
    assert.equal(isHighlighted(entry), false);
  }
});

test('resource activation highlights usage and Escape or outside click clears without changing step expansion', () => {
  const step = stepWith('s', resourceMessage('Seed:key'));
  step.effects = [effectOn(RESOURCE, { offsetMs: 3 })];
  const view = drill([step]);
  const entry = queryOne(view, '.step-entry');
  const reference = queryOne(view, RESOURCE_CONTROL);

  reference.dispatch('click');
  assert.equal(isHighlighted(entry), true);
  assert.equal(reference.getAttribute('aria-pressed'), 'true');
  assert.equal(isOpen(entry), false);
  assert.equal(view.querySelector('.resource-inspector'), null);

  pressEscape(reference);
  assert.equal(isHighlighted(entry), false);

  reference.dispatch('click');
  clickOutside();
  assert.equal(isHighlighted(entry), false);
  assert.equal(isOpen(entry), false);
});

// ---- step evidence and titles ----

test('expanded steps show logs directly and preserve notes without duplicate resource events', () => {
  const step = stepWith('s', resourceMessage('Seed:key'));
  step.offsetMs = 100;
  step.effects = [effectOn(RESOURCE, { offsetMs: 103, data: '<old>' })];
  const view = drill([step]);
  const entry = queryOne(view, '.step-entry');
  queryOne(entry, '.step-logs-toggle').dispatch('click');
  assert.equal(isOpen(entry), true);
  const body = queryOne(entry, '.step-body');
  assert.ok(body.querySelector('div.step-logs'), 'logs appear without a second disclosure');
  assert.equal(body.querySelector('details.step-logs'), null);
  assert.equal(body.querySelector('table'), null, 'resource evidence is rendered by the matrix');
  assert.ok(view.querySelector('.step-note'));
});

test('phase coloring uses matching authored prefix once with an empty flow gutter before status', () => {
  const title = message(part('Given '), part('Seed:key', RESOURCE.id));
  const step = { ...stepWith('s', title), phase: 'Given', index: 12, label: '13' };
  const head = queryOne(drill([step]), '.step-head');
  assert.equal(head.querySelector('.ph-chip'), null);
  assert.equal(head.querySelector('.pill'), null);
  assert.doesNotMatch(textOf(head), /#13/);

  const [gutter, status] = head.children;
  assert.ok(gutter.classList.contains('stw'));
  assert.ok(status.classList.contains('scenario-status'));
  assert.ok(status.classList.contains('passed'));
  assert.equal(status.getAttribute('aria-label'), 'passed');
  assert.equal(head.querySelector('.sx'), null);
  assert.ok(head.querySelector('.phase-given'));

  // The prefix is coloured only when it matches the step's phase.
  const mismatched = drill([{ ...step, phase: 'When' }]);
  assert.equal(mismatched.querySelector('.phase-given'), null);
  assert.equal(mismatched.querySelector('.phase-when'), null);
  assert.equal((textOf(queryOne(head, '.dn')).match(/Given/g) ?? []).length, 1);
});

test('phase-like resource text remains one fully clickable part', () => {
  for (const value of ['Given', 'Given item']) {
    const title = message(part(value, RESOURCE.id));
    const view = drill([{ ...stepWith('s', title), phase: 'Given' }]);
    const reference = queryOne(queryOne(view, '.dn'), RESOURCE_CONTROL);
    assert.equal(textOf(reference), value);
    reference.dispatch('click');
    assert.equal(isHighlighted(queryOne(view, '.step-entry')), true);
  }
});

test('a phase name cannot add classes or markup to its step row', () => {
  const phase = 'x open"><img src=x>';
  const view = drill([stepWithoutEvidence('s', { phase, displayName: `${phase} runs` })]);
  const entry = queryOne(view, '.step-entry');
  assert.equal(isOpen(entry), false);
  assert.equal(view.querySelector('img'), null);
  assert.equal(entry.className, 'step-entry status-passed');
});

test('a truncated log says where lines are missing, between its beginning and end', () => {
  const logMessages = [{ text: 'first' }, { text: 'Truncated: <9> lines', truncated: true }, { text: 'last' }];
  const view = drill([stepWithoutEvidence('s', { logMessages })]);
  const lines = queryOne(view, '.logs').children;
  assert.deepEqual(lines.map(textOf), ['first', 'Truncated: <9> lines', 'last']);
  assert.deepEqual(
    lines.map((line) => line.classList.contains('log-truncated')),
    [false, true, false],
  );
});

test('attachments use native collapsed disclosure and escaped captured content', () => {
  const step = stepWith('s', resourceMessage('key'));
  step.attachments = [{ name: 'response <body>', value: 'first\n<script>unsafe</script>' }];
  const view = drill([step]);
  const attachment = view.querySelector('details.att');
  assert.ok(attachment);
  assert.equal(attachment.getAttribute('open'), null);
  assert.ok(attachment.querySelector('.att-body'));
  assert.equal(attachment.querySelector('.exc'), null);
  assert.match(view.innerHTML, /&lt;script&gt;unsafe&lt;\/script&gt;/);
  assert.equal(view.innerHTML.includes('<script>unsafe'), false);
});

// ---- the resource hover card ----

/**
 * The pointer leaves the reference for a control on its card, then leaves for elsewhere and enters
 * the card itself: the card stays open throughout, including after the report's close delay.
 */
async function assertCardSurvivesPointerMovingOntoIt(
  view: FakeElement,
  reference: FakeElement,
  card: FakeElement,
): Promise<void> {
  reference.dispatch('mouseout', { relatedTarget: card.querySelector('[data-resource-copy="id"]') });
  assert.ok(view.querySelector('.resource-hover'));
  reference.dispatch('mouseout', { relatedTarget: el('div') });
  card.dispatch('mouseover');
  await delay(220);
  assert.ok(view.querySelector('.resource-hover'));
}

test('resource hover shows captured reference data, preserves highlighting and copies actual key and data', async () => {
  const copied = recordClipboard();
  const captured = '<preview>\n{"patient":"Alice"}';
  const title = message({ ...part('Appointment', RESOURCE.id, captured), dataTruncated: true });
  const view = drill([stepWith('hover', title)]);
  const reference = queryOne(view, RESOURCE_CONTROL);

  reference.dispatch('mouseover');
  const card = view.querySelector('.resource-hover');
  assert.ok(card);
  assert.equal(card.getAttribute('role'), 'dialog');
  assert.equal(textOf(queryOne(card, 'pre')), captured);
  assert.match(textOf(card), /truncated/i);
  assert.equal(reference.getAttribute('aria-pressed'), 'false');

  await assertCardSurvivesPointerMovingOntoIt(view, reference, card);

  reference.dispatch('click');
  assert.equal(reference.getAttribute('aria-pressed'), 'true');
  queryOne(card, '[data-resource-copy="id"]').dispatch('click');
  queryOne(card, '[data-resource-copy="data"]').dispatch('click');
  await clipboardWritten();
  assert.deepEqual(copied, [RESOURCE.key, captured]);
  assert.equal(reference.getAttribute('aria-pressed'), 'true');
  pressEscape(reference);
  assert.equal(view.querySelector('.resource-hover'), null);
});

test('resource hover offers copy ID, label and JSON side by side, and is wide enough to read', async () => {
  const copied = recordClipboard();
  const labelled = { ...RESOURCE, id: 'labelled', label: 'Alice Andersson' };
  const view = drill([stepWith('copy', message(part('Alice', labelled.id, '{"name":"Alice"}')))], {
    resources: [labelled],
  });

  queryOne(view, RESOURCE_CONTROL).dispatch('mouseover');
  const buttons = queryOne(view, '.resource-hover .resource-hover-actions').querySelectorAll('button');
  assert.deepEqual(
    buttons.map((button) => button.getAttribute('data-resource-copy')),
    ['id', 'label', 'data'],
  );
  assert.deepEqual(buttons.map(textOf), ['Copy ID', 'Copy label', 'Copy JSON']);
  for (const button of buttons) button.dispatch('click');
  await clipboardWritten();
  assert.deepEqual(copied, [labelled.key, 'Alice Andersson', JSON.stringify({ name: 'Alice' }, null, 2)]);
  pressEscape(queryOne(view, '.resource-hover'));
});

test('a resource without a label offers no label to copy', () => {
  const view = drill([stepWith('plain', message(part('Seed', RESOURCE.id)))]);

  queryOne(view, RESOURCE_CONTROL).dispatch('mouseover');

  assert.ok(queryOne(view, '[data-resource-copy="label"]').disabled, 'nothing to copy without a label');
  pressEscape(queryOne(view, '.resource-hover'));
});

test('the resource hover card is at least 420px and at most 640px wide, within the viewport', () => {
  // The fake DOM does no layout, so this reads the card's CSS rule from the template.
  const rule = /\.resource-hover\{[^}]*\}/.exec(template)?.[0];
  assert.ok(rule, 'the template styles .resource-hover');
  assert.match(rule, /max-width:min\(640px,/);
  assert.match(rule, /min-width:min\(420px,/);
});

test('identity-only resource focus never borrows data from another reference', () => {
  const other = { ...RESOURCE, id: 'other' };
  const step = stepWith('focus', message(part('id', RESOURCE.id)));
  step.effects = [effectOn(other, { data: 'unrelated' })];
  const view = drill([step], { resources: [RESOURCE, other] });
  const reference = queryOne(view, RESOURCE_CONTROL);
  const hoverText = (): string => textOf(queryOne(view, '.resource-hover'));

  reference.dispatch('focusin');
  const card = view.querySelector('.resource-hover');
  assert.ok(card);
  assert.match(textOf(card), /No captured data/);
  assert.ok(queryOne(card, '[data-resource-copy="data"]').disabled);
  pressEscape(reference);

  // Not from an effect on the same resource...
  step.effects.push(effectOn(RESOURCE, { data: 'matching snapshot' }));
  reference.dispatch('focusin');
  assert.match(hoverText(), /No captured data/);
  pressEscape(reference);

  // ...nor from a note that references it.
  step.effects = [];
  step.noteMessages = [message(part('', RESOURCE.id, 'captured note snapshot'))];
  reference.dispatch('focusin');
  assert.match(hoverText(), /No captured data/);
  pressEscape(reference);
});

test('each resource reference displays its own snapshot and copies complete formatted JSON', async () => {
  const copied = recordClipboard();
  const named = { ...RESOURCE, type: 'Appointment', qualifiedType: 'Ns.AppointmentDto' };
  const before = '{"$id":"1","state":"before"}';
  const after = '{"$id":"1","state":"after"}';
  const steps = [
    stepWith('before', resourceMessageWithData('Appointment', before)),
    stepWith('after', resourceMessageWithData('Appointment', after)),
  ];
  const view = drill(steps, { resources: [named] });
  const references = view.querySelectorAll('.step-entry').map((entry) => queryOne(entry, RESOURCE_CONTROL));
  const shownSnapshot = (): Record<string, unknown> =>
    parseObject(textOf(queryOne(queryOne(view, '.resource-hover'), 'pre')));

  references[0].dispatch('focusin');
  const card = queryOne(view, '.resource-hover');
  assert.equal(textOf(queryOne(card, '.resource-hover-title')), `Appointment · ${RESOURCE.key}`);
  assert.equal(queryOne(card, '.resource-hover-id').parentElement, card.querySelector('.resource-hover-title'));
  assert.equal(card.querySelector('.resource-hover-empty'), null);
  assert.equal(shownSnapshot().$id, undefined);
  assert.equal(shownSnapshot().state, 'before');
  queryOne(card, '[data-resource-copy="data"]').dispatch('click');
  await clipboardWritten();
  assert.deepEqual(copied, [reportScript.formatResourceSnapshot(before, true)]);

  references[1].dispatch('focusin');
  assert.equal(shownSnapshot().state, 'after');
  pressEscape(references[1]);
});

test('resource JSON presentation preserves large integers and decimal precision verbatim', () => {
  const raw = String.raw`{"id":9007199254740993,"amount":0.10000000000000000001,"text":"braces: {} [] \"quoted\"","empty":[]}`;
  assert.doesNotThrow(() => JSON.parse(raw));
  const view = drill([stepWith('precise', resourceMessageWithData('value', raw))]);
  const reference = queryOne(view, RESOURCE_CONTROL);
  reference.dispatch('mouseover');
  const display = textOf(queryOne(queryOne(view, '.resource-hover'), 'pre'));
  assert.match(display, /9007199254740993/);
  assert.match(display, /0\.10000000000000000001/);
  assert.match(display, /braces: \{\} \[\]/);
  assert.ok(display.includes('\n'));
  pressEscape(reference);
});

test('snapshot presentation hides unused serializer IDs without removing real IDs or JSON reference information', () => {
  // The same object with its serializer $id properties in different positions.
  const sameObject = [
    '{"$id":"1","Id":7,"nested":{"$id":"2","Name":"Alice"}}',
    '{"Id":7,"$id":"1","nested":{"Name":"Alice","$id":"2"}}',
    '{"Id":7,"nested":{"$id":"2","Name":"Alice"},"$id":"1"}',
  ];
  for (const raw of sameObject) {
    assert.deepEqual(parseObject(reportScript.formatResourceSnapshot(raw)), { Id: 7, nested: { Name: 'Alice' } });
  }
  assert.equal(reportScript.formatResourceSnapshot('{"$id":"1"}'), '{}');
  const idInsideText = '{"text":"\\"$id\\":\\"1\\"","$id":"1"}';
  assert.equal(parseObject(reportScript.formatResourceSnapshot(idInsideText)).text, '"$id":"1"');
  // A $ref uses the $id, so both stay.
  const cycle = '{"$id":"1","self":{"$ref":"1"}}';
  assert.deepEqual(parseObject(reportScript.formatResourceSnapshot(cycle)), parseObject(cycle));
});

// ---- lifecycle rows ----

test('lifecycle rows stay visible without number badges and retain their lifecycle status', () => {
  const steps = [
    lifecycleStep('setup', { label: '0', displayName: 'Setup' }),
    { ...stepWith('given', null), label: '1', displayName: 'Teardown' },
    lifecycleStep('teardown', { label: '2', status: 'failed', displayName: 'Cleanup' }),
  ];
  const entries = drill(steps).querySelectorAll('.step-entry');
  assert.equal(entries.length, 3);
  assert.equal(entries[0].querySelector('.sx'), null);
  assert.equal(entries[1].querySelector('.sx'), null);
  assert.ok(entries[0].classList.contains('step-lifecycle'));
  assert.equal(entries[1].classList.contains('step-lifecycle'), false);
  assert.ok(entries[2].classList.contains('step-lifecycle'));
  assert.ok(entries[2].querySelector('.scenario-status.failed'));
});

test('skipped and not-taken step names are struck through without removing resource links', () => {
  const statuses = ['skipped', 'not-taken', 'passed', 'failed'];
  const steps = statuses.map((status) => ({ ...stepWith(status, resourceMessage('Named resource')), status }));
  const entries = drill(steps).querySelectorAll('.step-entry');
  entries.forEach((entry, index) => {
    const name = queryOne(entry, '.dn');
    const struckThrough = index < 2;
    assert.equal(entry.querySelector('.sx'), null);
    assert.equal(Boolean(name.querySelector('s')), struckThrough);
    assert.equal(textOf(name), 'Named resource');
    assert.ok(name.querySelector(RESOURCE_CONTROL));
  });
});

test('successful lifecycle rows without evidence have no disclosure control', () => {
  const step = stepWithoutEvidence('setup', { label: '0', isLifecycle: true, displayName: 'Setup' });
  const entry = queryOne(drill([step]), '.step-entry');
  assert.equal(entry.querySelector('.step-evidence-toggle,.lifecycle-toggle'), null);
  assert.equal(entry.querySelector('.step-body'), null);
  queryOne(entry, '.dn').dispatch('click');
  assert.equal(isOpen(entry), false);
  assert.equal(entry.querySelector('.sx'), null);
  assert.ok(entry.querySelector('.scenario-status.passed'));
});

test('lifecycle disclosure retains its body and failed lifecycle rows stay fully revealed', () => {
  const steps = [
    lifecycleStep('teardown', { label: '2', displayName: 'Teardown', logMessages: [{ text: 'Cleanup finished' }] }),
    lifecycleStep('failed', { label: '0', status: 'failed', displayName: 'Setup', exception: 'Startup failed' }),
  ];
  const [teardown, failedSetup] = drill(steps).querySelectorAll('.step-entry');
  queryOne(teardown, '.step-logs-toggle').dispatch('click');
  assert.equal(isOpen(teardown), true);
  assert.match(textOf(queryOne(teardown, '.step-body')), /Cleanup finished/);
  assert.equal(isOpen(failedSetup), true);
  assert.ok(failedSetup.querySelector('.scenario-status.failed'));
  assert.equal(failedSetup.querySelector('.lifecycle-toggle'), null);
  assert.match(textOf(queryOne(failedSetup, '.step-body')), /Startup failed/);
});

test('ordinary steps named Setup do not acquire compact lifecycle controls', () => {
  const entry = queryOne(drill([stepWithoutEvidence('ordinary', { displayName: 'Setup' })]), '.step-entry');
  assert.equal(entry.classList.contains('step-lifecycle'), false);
  assert.equal(entry.querySelector('.lifecycle-toggle'), null);
});

// ---- evidence glyphs ----

type EvidenceKind = 'logs' | 'attachments';

/** The step is open on `shown`: that glyph pressed, that panel alone visible. */
function assertEvidenceShows(entry: FakeElement, glyphs: Record<EvidenceKind, FakeElement>, shown: EvidenceKind): void {
  const hidden = shown === 'logs' ? 'attachments' : 'logs';
  assert.equal(isOpen(entry), true);
  assert.equal(glyphs[shown].getAttribute('aria-expanded'), 'true');
  assert.equal(glyphs[hidden].getAttribute('aria-expanded'), 'false');
  assert.equal(queryOne(entry, `[data-evidence-panel="${shown}"]`).hidden, false);
  assert.equal(queryOne(entry, `[data-evidence-panel="${hidden}"]`).hidden, true);
}

test('evidence glyphs independently show logs and attachments without title disclosure', () => {
  const attachments = [{ name: 'response.txt', value: 'Captured response' }];
  const entry = queryOne(drill([{ ...stepWith('evidence', resourceMessage('patient')), attachments }]), '.step-entry');
  const head = queryOne(entry, '.step-head');
  const logs = head.querySelector('.step-logs-toggle');
  const attachmentsGlyph = head.querySelector('.step-attachments-toggle');
  assert.ok(logs);
  assert.ok(attachmentsGlyph);
  const glyphs = { logs, attachments: attachmentsGlyph };
  assert.equal(textOf(glyphs.logs), '');
  assert.equal(textOf(glyphs.attachments), '');
  assert.equal(head.querySelector('.step-expander,.lifecycle-toggle'), null);
  assert.ok(head.children[0].classList.contains('stw'));

  queryOne(head, '.dn').dispatch('click');
  assert.equal(isOpen(entry), false, 'Titles do not disclose evidence');
  glyphs.logs.dispatch('click');
  assertEvidenceShows(entry, glyphs, 'logs');
  glyphs.attachments.dispatch('click');
  assertEvidenceShows(entry, glyphs, 'attachments');
  glyphs.attachments.dispatch('click');
  assert.equal(isOpen(entry), false);
  assert.equal(glyphs.attachments.getAttribute('aria-expanded'), 'false');
});

test('evidence glyphs only exist for available categories and errors open as log details', () => {
  const empty = stepWithoutEvidence('empty');
  const onlyAttachment = { ...empty, stepId: 'attachment', attachments: [{ name: 'result.txt', value: 'Result' }] };
  const failed = { ...empty, stepId: 'failed', status: 'failed', exception: 'Failure details' };
  const entries = drill([empty, onlyAttachment, failed]).querySelectorAll('.step-entry');
  assert.equal(entries[0].querySelector('.step-evidence-toggle'), null);
  assert.equal(entries[1].querySelector('.step-logs-toggle'), null);
  assert.ok(entries[1].querySelector('.step-attachments-toggle'));
  assert.equal(isOpen(entries[2]), true);
  assert.equal(queryOne(entries[2], '.step-logs-toggle').getAttribute('aria-expanded'), 'true');
  assert.match(textOf(queryOne(entries[2], '.step-body')), /Failure details/);
});

// ---- copying parts of a snapshot ----

/** The copy button for a JSON value whose copy text parses to an object with `items`. */
function findNestedObjectToken(tokens: FakeElement[]): FakeElement | undefined {
  return tokens.find((token) => {
    try {
      return Boolean(parseObject(token.getAttribute('data-copy-text') ?? 'null').items);
    } catch {
      return false;
    }
  });
}

/** A key name, a raw string and the exact scalars each have a labelled copy button that copies them verbatim. */
async function assertScalarTokensCopyTheirText(tokens: FakeElement[], copied: string[]): Promise<void> {
  for (const text of ['name', 'Alice "A" <script>', '9007199254740993', 'true', 'null']) {
    const token = tokens.find((candidate) => candidate.getAttribute('data-copy-text') === text);
    assert.ok(token, text);
    assert.ok(token.getAttribute('aria-label'));
    assert.ok(token.getAttribute('title'));
    token.dispatch('click');
    await clipboardWritten();
    assert.equal(copied.at(-1), text);
    assert.equal(token.getAttribute('data-copy-state'), 'copied');
  }
}

test('resource JSON tokens copy names, raw strings, precise values and complete subtrees', async () => {
  const copied = recordClipboard();
  const raw = String.raw`{"$id":"1","name":"Alice \"A\" <script>","count":9007199254740993,"active":true,"nothing":null,"nested":{"$id":"2","items":["first",0.10000000000000000001]}}`;
  const view = drill([stepWith('tokens', message(part('resource', RESOURCE.id, raw)))]);
  const reference = queryOne(view, RESOURCE_CONTROL);
  reference.dispatch('focusin');
  const card = queryOne(view, '.resource-hover');
  const keys = card.querySelectorAll('.resource-json-key').map(textOf);
  assert.deepEqual(keys, ['"name"', '"count"', '"active"', '"nothing"', '"nested"', '"items"']);
  assert.equal(card.querySelector('script'), null);

  const tokens = card.querySelectorAll('[data-resource-copy="token"]');
  await assertScalarTokensCopyTheirText(tokens, copied);

  // A subtree copies whole, keeping its serializer $id and exact numbers.
  const nested = findNestedObjectToken(tokens);
  assert.ok(nested);
  nested.dispatch('click');
  await clipboardWritten();
  assert.match(lastCopied(copied), /9007199254740993|0\.10000000000000000001/);
  assert.equal(parseObject(lastCopied(copied)).$id, '2');

  queryOne(card, '[data-resource-copy="data"]').dispatch('click');
  await clipboardWritten();
  assert.equal(copied.at(-1), reportScript.formatResourceSnapshot(raw, true));
  assert.equal(parseObject(lastCopied(copied)).$id, '1');
  assert.equal(reference.getAttribute('aria-pressed'), 'false');
  pressEscape(reference);
});
