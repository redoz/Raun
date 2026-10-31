// Opening and closing: scenario cards (and the spacing between neighbours as they open), and a
// step's evidence (its logs) inside the matrix. Motion must settle cleanly, survive interruptions,
// and step aside for people who ask for reduced motion.
const { expectNear } = require('../support/layout');
const { test, expect } = require('../support/fixtures');
const {
  MATRIX_VIEWPORT,
  SAMPLE,
  buildEveryScenario,
  openEveryScenario,
  stepRowOf,
} = require('../support/resource-matrix');
const {
  scenarioOpenCloseRoundTrip,
  scenarioOpenCloseImmediately,
  stateAfterRapidToggles,
  marginsThroughDisclosure,
  NeighborCards,
  stepAnimationSettled,
  logOffsetFromStatus,
  continuationsBesideBody,
  stepAfterReversedClose,
  stepMotionState,
} = require('../support/resource-matrix-measure');

test.use({ viewport: MATRIX_VIEWPORT });

/** The travel reminder card, collapsed, after every card has built its rows once. */
async function travelReminderCard(openReport, page) {
  const card = (await openReport()).card(SAMPLE.travelReminder);
  await buildEveryScenario(page);
  await card.animationsSettled();
  return card;
}

test.describe('a scenario card', () => {
  test('animates open and closed, and settles at its natural height', async ({ openReport, page }) => {
    const card = await travelReminderCard(openReport, page);

    const motion = await scenarioOpenCloseRoundTrip(card.root);

    expect(motion.animatedOpen, 'opening animates').toBe(true);
    expect(motion.animatedClose, 'closing animates').toBe(true);
    expect(motion.expandedHeight, 'the open body has height').toBeGreaterThan(0);
    expect(motion.closedHeight, 'the closed body has none').toBe(0);
  });

  test('opens and closes without animation when reduced motion is preferred', async ({ openReport, page }) => {
    const card = await travelReminderCard(openReport, page);
    await page.emulateMedia({ reducedMotion: 'reduce' });

    const motion = await scenarioOpenCloseImmediately(card.root);

    expect(motion.animation, 'no disclosure animation').toBe(false);
    expect(motion.expandedHeight).toBeGreaterThan(0);
    expect(motion.closedHeight).toBe(0);
  });

  test('settles open after rapid toggles, without a stale animation or clipped content', async ({
    openReport,
    page,
  }) => {
    const card = await travelReminderCard(openReport, page);

    const settled = await stateAfterRapidToggles(card.root);

    expect(settled.collapsed).toBe(false);
    expect(settled.animating).toBe(false);
    expect(settled.revealHeight).toBeGreaterThan(0);
  });
});

// An open card has 8px margins above and below; a collapsed one has none. Margins of two
// neighbours add up (0, 8 or 16px apart) rather than collapsing into each other.
const PAIR_STATES = [
  { upperOpen: false, lowerOpen: false, gap: 0 },
  { upperOpen: true, lowerOpen: false, gap: 8 },
  { upperOpen: false, lowerOpen: true, gap: 8 },
  { upperOpen: true, lowerOpen: true, gap: 16 },
];

/** The first group with two cards in a row, with every card on the page open first. */
async function neighbours(openReport, page) {
  await openReport();
  await openEveryScenario(page);
  return new NeighborCards(
    page
      .locator('.group')
      .filter({ has: page.locator('.card + .card') })
      .first(),
  );
}

async function expectPairSpacing(pair, { upperOpen, lowerOpen, gap }, collapsed) {
  await pair.setOpen(upperOpen, lowerOpen);
  const geometry = await pair.geometry();
  const state = JSON.stringify({ upperOpen, lowerOpen, geometry });
  expectNear(geometry[1].top - geometry[0].bottom, gap, { under: 1 }, `scenario margins add up: ${state}`);
  for (const [index, open] of [upperOpen, lowerOpen].entries()) {
    expect(geometry[index].marginTop).toBe(open ? 8 : 0);
    expect(geometry[index].marginBottom).toBe(open ? 8 : 0);
    if (open) continue;
    for (const property of ['height', 'padding', 'headTop', 'headHeight']) {
      expect(geometry[index][property], `a collapsed neighbour keeps its own ${property}`).toBe(
        collapsed[index][property],
      );
    }
  }
  const before = await pair.geometry();
  const other = upperOpen ? pair.lower : pair.upper;
  await other.hover();
  expect(await pair.geometry(), 'hover changes appearance without moving scenarios').toEqual(before);
  await other.locator('.card-head').focus();
  expect(await pair.geometry(), 'focus does not change scenario spacing').toEqual(before);
}

test.describe('neighbouring scenarios', () => {
  for (const width of [1600, 560]) {
    test(`at ${width}px, each card's margins depend only on whether it is open`, async ({ openReport, page }) => {
      const pair = await neighbours(openReport, page);
      await page.setViewportSize({ width, height: 1100 });
      if (width === 560) {
        // A title that wraps at this width, so the collapsed card is taller than one line.
        await pair.upper
          .locator('.scenario-title')
          .evaluate(
            (title) =>
              (title.textContent =
                'A wrapped scenario title that remains stable when the neighboring scenario is expanded or collapsed'),
          );
      }
      await pair.setOpen(false, false);
      const collapsed = await pair.geometry();

      for (const states of PAIR_STATES) await expectPairSpacing(pair, states, collapsed);

      for (const edge of await pair.edgeMargins()) {
        expect(edge.top, 'the first and last card of a group follow the same rule').toBe(edge.open ? 8 : 0);
        expect(edge.bottom, 'the first and last card of a group follow the same rule').toBe(edge.open ? 8 : 0);
      }
    });
  }

  test('margins grow with the body while a card opens, and reverse from where they are', async ({
    openReport,
    page,
  }) => {
    const pair = await neighbours(openReport, page);
    await pair.setOpen(false, false);

    const motion = await marginsThroughDisclosure(pair.lower);

    expect(motion.start, 'opening starts at the current collapsed geometry').toEqual({ top: 0, bottom: 0, body: 0 });
    expect(motion.middle.top, 'margins expand with the body').toBeGreaterThan(0);
    expect(motion.middle.top).toBeLessThan(8);
    expect(motion.middle.bottom, 'top and bottom margins move together').toBe(motion.middle.top);
    expect(motion.middle.body).toBeGreaterThan(0);
    for (const key of ['top', 'bottom', 'body']) {
      expectNear(motion.reversed[key], motion.middle[key], { under: 1 }, `reversal keeps the current ${key}`);
    }
    expect(motion.end).toEqual({ top: 0, bottom: 0, body: 0 });
    expect(motion.stale, 'no animation state is left behind').toBe(false);
  });

  test('with reduced motion, spacing applies immediately', async ({ openReport, page }) => {
    const pair = await neighbours(openReport, page);
    await pair.setOpen(false, false);
    await page.emulateMedia({ reducedMotion: 'reduce' });

    await pair.setOpen(true, true);

    expect((await pair.geometry())[0].marginBottom).toBe(8);
    expect(await pair.lower.evaluate((card) => card.getAnimations({ subtree: true }).length)).toBe(0);
  });
});

/** The travel reminder, open, and the toggle and row of its first ordinary step with a body. */
async function firstStepWithEvidence(openReport) {
  const card = (await openReport()).card(SAMPLE.travelReminder);
  await card.open();
  const toggle = card.root.locator('.step-entry.has-body:not(.step-lifecycle) .step-logs-toggle').first();
  return { card, toggle, row: stepRowOf(toggle) };
}

test.describe("a step's evidence", () => {
  test('opens straight to its logs, aligned with the status marker', async ({ openReport }) => {
    const { toggle, row } = await firstStepWithEvidence(openReport);

    await toggle.click();
    await expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await stepAnimationSettled(row);

    await expect(row.locator('.step-logs summary'), 'logs need no second disclosure control').toHaveCount(0);
    await expect(row.locator('.logs'), 'logs are visible as soon as the step expands').toBeVisible();
    expectNear(await logOffsetFromStatus(row), 0, { under: 1 }, 'log text lines up with the status marker');
  });

  test('keeps every lane border running beside it', async ({ openReport }) => {
    const { toggle, row } = await firstStepWithEvidence(openReport);
    await toggle.click();
    await stepAnimationSettled(row);

    const { lanes, continuations } = await continuationsBesideBody(row);

    expect(continuations.length, 'one continuation per lane').toBe(lanes);
    for (const continuation of continuations) {
      expect(continuation, 'each lane border spans the whole body, solid').toEqual({
        spansBody: true,
        border: 'solid',
      });
    }
  });

  test('stays open and interactive when a close is reversed midway', async ({ openReport }) => {
    const { toggle, row } = await firstStepWithEvidence(openReport);
    await toggle.click();

    const state = await stepAfterReversedClose(row);

    expect(state.open).toBe(true);
    expect(state.inert).toBe(false);
    expect(state.middleHeight).toBeGreaterThan(0);
  });

  test('gives its space back when closed', async ({ openReport }) => {
    const { card, toggle, row } = await firstStepWithEvidence(openReport);
    const scroller = card.root.locator('.matrix-scroll');
    const heightBefore = await scroller.evaluate((node) => node.scrollHeight);

    await toggle.click();
    await stepAnimationSettled(row);
    await toggle.click();
    await stepAnimationSettled(row);

    expect(await scroller.evaluate((node) => node.scrollHeight)).toBeLessThanOrEqual(heightBefore + 2);
  });

  test('opens and closes at once when reduced motion is preferred', async ({ openReport, page }) => {
    const { toggle, row } = await firstStepWithEvidence(openReport);
    await page.emulateMedia({ reducedMotion: 'reduce' });

    await toggle.click();
    expect(await stepMotionState(row), 'reduced motion expands evidence immediately').toEqual({
      animating: false,
      inert: false,
    });
    await toggle.click();
    expect(await stepMotionState(row), 'reduced motion collapses evidence immediately').toEqual({
      animating: false,
      inert: true,
    });
  });
});
