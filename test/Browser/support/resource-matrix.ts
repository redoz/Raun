// The resource matrix: the columns ("lanes") a scenario card shows beside its step rows, one per
// resource the scenario touched, with a marker ("event") in each row that created, read, updated or
// deleted that resource. When the lanes do not fit, they fold into one activity column that opens
// the full lanes in a popover.
//
// This module holds what more than one matrix spec uses: the window sizes, narrowing the sample to
// one scenario, opening every scenario, and the check that step notes sit under their titles.
import { expect, type Locator, type Page } from '@playwright/test';
import { expectNear } from './layout.ts';
import { scenarioNamed } from './sample-scenarios.ts';
import type { ReportEffect, ReportModel, ReportScenario } from './report-model.ts';

/** Most checks were written against a wide desktop window; geometry tolerances assume it. */
export const MATRIX_VIEWPORT = { width: 1600, height: 1100 };
/** Wide enough that even the crowded fixture's lanes fit inline. */
export const WIDE_VIEWPORT = { width: 2400, height: 1100 };

/** Every effect the steps of `scenario` recorded, in step order. */
export const effectsOf = (scenario: ReportScenario): ReportEffect[] => scenario.steps.flatMap((step) => step.effects);

/**
 * The model with only the scenario named `displayName` left in it, so the page holds exactly one
 * card. Changes the model in place (the test's own copy) and returns it.
 */
export function onlyScenario(model: ReportModel, displayName: string): ReportModel {
  model.scenarios = [scenarioNamed(model, displayName)];
  return model;
}

// ---------------------------------------------------------------------------------------------
// Opening scenarios. Collapsed cards build their step rows (and matrix) on first open.
// ---------------------------------------------------------------------------------------------

/** Opens and closes every collapsed card at once, so every card has built its matrix. */
export function buildEveryScenario(page: Page): Promise<void> {
  return page.evaluate(() => {
    for (const head of document.querySelectorAll<HTMLElement>('.card.collapsed .card-head')) {
      head.click();
      head.click();
    }
  });
}

/** Opens every collapsed card and waits until every animation on the page has finished. */
export async function openEveryScenario(page: Page): Promise<void> {
  await page.evaluate(() => {
    for (const head of document.querySelectorAll<HTMLElement>('.card.collapsed .card-head')) head.click();
  });
  await settlePageAnimations(page);
}

/** Waits for every running animation on the page; a cancelled one counts as settled. */
async function settlePageAnimations(page: Page): Promise<void> {
  await page.evaluate(() =>
    Promise.all(document.getAnimations().map((animation) => animation.finished.catch(() => undefined))),
  );
}

/** The step row (`.step-entry`) that contains `locator`. */
export const stepRowOf = (locator: Locator): Locator =>
  locator.locator('xpath=ancestor::*[contains(@class,"step-entry")][1]');

// ---------------------------------------------------------------------------------------------
// Assertions shared by more than one spec.
// ---------------------------------------------------------------------------------------------

/**
 * Step notes in the matrix sit right under their title (same left edge within 1px, 1-5px below),
 * and the step's timing background covers the whole note but stops before the first lane.
 */
export async function expectNotesAlignedWithTitles(page: Page): Promise<void> {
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

interface NoteOffset {
  /** The note's left edge minus the title's left edge. */
  left: number;
  /** The note's top minus the title's bottom. */
  gap: number;
}

/** For every matrix step note: its left edge relative to the step title, and its gap below the title. */
function noteOffsetsFromTitles(page: Page): Promise<NoteOffset[]> {
  return page.locator('.matrix-row>.step-notes').evaluateAll((nodes) =>
    nodes.map((node) => {
      const noteElement = node.querySelector('.step-note');
      const titleElement = node.parentElement?.querySelector('.step-head .dn');
      if (!noteElement || !titleElement) throw new Error('a matrix step note has no note or no step title');
      const note = noteElement.getBoundingClientRect();
      const title = titleElement.getBoundingClientRect();
      return { left: note.left - title.left, gap: note.top - title.bottom };
    }),
  );
}

interface TimingBesideNotes {
  /** The row's data-step. */
  step: string;
  track: { top: number; bottom: number; right: number };
  notes: { top: number; bottom: number };
  /** Left edge of the row's first visible matrix cell; undefined when it has none. */
  cellLeft: number | undefined;
}

/**
 * For every visible step row with notes: the timing background (gantt track), the notes, and the
 * left edge of the row's first visible matrix cell (none when the row has no visible cell).
 */
function timingBackgroundsBesideNotes(page: Page): Promise<TimingBesideNotes[]> {
  return page.locator('.step-entry:has(>.step-notes)').evaluateAll((rows: HTMLElement[]) =>
    rows
      .filter((row) => row.getBoundingClientRect().height > 0)
      .map((row) => {
        const trackElement = row.querySelector('.gantt-track');
        const notesElement = row.querySelector('.step-notes');
        if (!trackElement || !notesElement)
          throw new Error(`step row ${row.dataset.step ?? '?'} has no gantt track or notes`);
        const track = trackElement.getBoundingClientRect();
        const notes = notesElement.getBoundingClientRect();
        const cell = Array.from(row.querySelectorAll('.matrix-cell,.matrix-summary-cell'))
          .map((candidate) => candidate.getBoundingClientRect())
          .find((rect) => rect.width > 0);
        return {
          step: row.dataset.step ?? '(no data-step)',
          track: { top: track.top, bottom: track.bottom, right: track.right },
          notes: { top: notes.top, bottom: notes.bottom },
          cellLeft: cell?.left,
        };
      }),
  );
}

// ---------------------------------------------------------------------------------------------
// Looking things up in the model.
// ---------------------------------------------------------------------------------------------

/** `value`, or a clear error naming `what` was expected when it is missing (a find that matched nothing). */
export function defined<T>(value: T | undefined, what: string): T {
  if (value === undefined) throw new Error(`Expected ${what}, but there is none`);
  return value;
}
