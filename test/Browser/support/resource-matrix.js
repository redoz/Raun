// The resource matrix: the columns ("lanes") a scenario card shows beside its step rows, one per
// resource the scenario touched, with a marker ("event") in each row that created, read, updated or
// deleted that resource. When the lanes do not fit, they fold into one activity column that opens
// the full lanes in a popover.
//
// This module holds what more than one matrix spec uses: the window sizes, narrowing the sample to
// one scenario, opening every scenario, and the check that step notes sit under their titles.
const { expectNear } = require('./layout');
const { expect } = require('@playwright/test');
const { scenarioNamed } = require('./sample-scenarios');

/** Most checks were written against a wide desktop window; geometry tolerances assume it. */
const MATRIX_VIEWPORT = { width: 1600, height: 1100 };
/** Wide enough that even the crowded fixture's lanes fit inline. */
const WIDE_VIEWPORT = { width: 2400, height: 1100 };

/** Every effect the steps of `scenario` recorded, in step order. */
const effectsOf = (scenario) => scenario.steps.flatMap((step) => step.effects);

/**
 * The model with only the scenario named `displayName` left in it, so the page holds exactly one
 * card. Changes the model in place (the test's own copy) and returns it.
 */
function onlyScenario(model, displayName) {
  model.scenarios = [scenarioNamed(model, displayName)];
  return model;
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

/** For every matrix step note: its left edge relative to the step title, and its gap below the title. */
function noteOffsetsFromTitles(page) {
  return page.locator('.matrix-row>.step-notes').evaluateAll((nodes) =>
    nodes.map((node) => {
      const note = node.querySelector('.step-note').getBoundingClientRect();
      const title = node.parentElement.querySelector('.step-head .dn').getBoundingClientRect();
      return { left: note.left - title.left, gap: note.top - title.bottom };
    }),
  );
}

/**
 * For every visible step row with notes: the timing background (gantt track), the notes, and the
 * left edge of the row's first visible matrix cell (none when the row has no visible cell).
 */
function timingBackgroundsBesideNotes(page) {
  return page.locator('.step-entry:has(>.step-notes)').evaluateAll((rows) =>
    rows
      .filter((row) => row.getBoundingClientRect().height > 0)
      .map((row) => {
        const track = row.querySelector('.gantt-track').getBoundingClientRect();
        const notes = row.querySelector('.step-notes').getBoundingClientRect();
        const cell = Array.from(row.querySelectorAll('.matrix-cell,.matrix-summary-cell'))
          .map((candidate) => candidate.getBoundingClientRect())
          .find((rect) => rect.width > 0);
        return {
          step: row.dataset.step,
          track: { top: track.top, bottom: track.bottom, right: track.right },
          notes: { top: notes.top, bottom: notes.bottom },
          cellLeft: cell?.left,
        };
      }),
  );
}

module.exports = {
  MATRIX_VIEWPORT,
  WIDE_VIEWPORT,
  effectsOf,
  onlyScenario,
  buildEveryScenario,
  openEveryScenario,
  stepRowOf,
  expectNotesAlignedWithTitles,
};
