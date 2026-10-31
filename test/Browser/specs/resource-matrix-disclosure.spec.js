// Opening and closing: scenario cards (and the spacing between neighbours as they open), and a
// step's evidence (its logs) inside the matrix. Motion must settle cleanly, survive interruptions,
// and step aside for people who ask for reduced motion.
const { test, expect } = require('../support/fixtures');
const { expectNear } = require('../support/layout');
const { stepAnimationSettled } = require('../support/report-page');
const { SAMPLE } = require('../support/sample-scenarios');
const { MATRIX_VIEWPORT, buildEveryScenario, openEveryScenario, stepRowOf } = require('../support/resource-matrix');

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

/** Gives the upper card a title that wraps at 560px, so the collapsed card is taller than one line. */
const wrapUpperTitle = (pair) =>
  pair.upper
    .locator('.scenario-title')
    .evaluate(
      (title) =>
        (title.textContent =
          'A wrapped scenario title that remains stable when the neighboring scenario is expanded or collapsed'),
    );

// At 560px the upper card's title wraps; at 1600px the cards keep the sample's titles.
const NEIGHBOUR_WIDTHS = [
  { width: 1600, prepare: async () => {} },
  { width: 560, prepare: wrapUpperTitle },
];

test.describe('neighbouring scenarios', () => {
  for (const { width, prepare } of NEIGHBOUR_WIDTHS) {
    test(`at ${width}px, each card's margins depend only on whether it is open`, async ({ openReport, page }) => {
      const pair = await neighbours(openReport, page);
      await page.setViewportSize({ width, height: 1100 });
      await prepare(pair);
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

    expect(lanes, 'the travel reminder has lanes').toBeGreaterThan(0);
    expect(continuations, 'one continuation per lane').toHaveLength(lanes);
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

// ---------------------------------------------------------------------------------------------
// Measurements used only by this file. Each runs in the page and returns plain numbers or strings.

/**
 * Opens the collapsed card and closes it again by clicking its head, noting whether each click
 * started an animation and the height of the revealed body once each one finished.
 */
function scenarioOpenCloseRoundTrip(card) {
  return card.evaluate(async (element) => {
    const head = element.querySelector('.card-head');
    const revealHeight = () => element.querySelector('.scenario-reveal').getBoundingClientRect().height;
    head.click();
    const opening = element.scenarioAnimation;
    if (opening) await opening.finished;
    const expandedHeight = revealHeight();
    head.click();
    const closing = element.scenarioAnimation;
    if (closing) await closing.finished;
    return {
      animatedOpen: Boolean(opening),
      animatedClose: Boolean(closing),
      expandedHeight,
      closedHeight: revealHeight(),
    };
  });
}

/** Like scenarioOpenCloseRoundTrip, but measures right after each click without waiting. */
function scenarioOpenCloseImmediately(card) {
  return card.evaluate((element) => {
    const head = element.querySelector('.card-head');
    const revealHeight = () => element.querySelector('.scenario-reveal').getBoundingClientRect().height;
    head.click();
    const animation = Boolean(element.scenarioAnimation);
    const expandedHeight = revealHeight();
    head.click();
    return { animation, expandedHeight, closedHeight: revealHeight() };
  });
}

/**
 * Clicks the collapsed card's head three times, 30ms and 20ms apart (open, close, open), waits
 * for the last animation, and reports how the card settled; then closes it again.
 */
function stateAfterRapidToggles(card) {
  return card.evaluate(async (element) => {
    const head = element.querySelector('.card-head');
    const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
    head.click();
    await pause(30);
    head.click();
    await pause(20);
    head.click();
    if (element.scenarioAnimation) await element.scenarioAnimation.finished;
    const settled = {
      collapsed: element.classList.contains('collapsed'),
      animating: element.classList.contains('is-animating'),
      revealHeight: element.querySelector('.scenario-reveal').getBoundingClientRect().height,
    };
    head.click();
    if (element.scenarioAnimation) await element.scenarioAnimation.finished;
    return settled;
  });
}

/**
 * Margins and body height of a collapsed card while it opens and closes, by pausing its
 * animations: at the start of opening, 80ms into it, at the start of the reversal that a second
 * click makes, and after the reversal finished; plus whether any animation state was left behind.
 */
function marginsThroughDisclosure(card) {
  return card.evaluate(async (element) => {
    const head = element.querySelector('.card-head');
    const measure = () => {
      const style = getComputedStyle(element);
      return {
        top: parseFloat(style.marginTop),
        bottom: parseFloat(style.marginBottom),
        body: element.querySelector('.scenario-reveal').getBoundingClientRect().height,
      };
    };
    head.click();
    const opening = element.scenarioAnimation;
    opening.pause();
    opening.currentTime = 0;
    const start = measure();
    opening.currentTime = 80;
    const middle = measure();
    head.click();
    const closing = element.scenarioAnimation;
    closing.pause();
    closing.currentTime = 0;
    const reversed = measure();
    closing.play();
    await closing.finished;
    const stale = element.classList.contains('is-animating') || Boolean(element.scenarioAnimation);
    return { start, middle, reversed, end: measure(), stale };
  });
}

/** The two cards of `group` that neighbour each other first, and their spacing. */
class NeighborCards {
  constructor(group) {
    this.cards = group.locator('.card');
    this.upper = this.cards.nth(0);
    this.lower = this.cards.nth(1);
  }

  /** Opens or closes the first two cards (true = open) and waits for every animation in the group. */
  async setOpen(upperOpen, lowerOpen) {
    await this.cards.evaluateAll(
      (cards, states) => {
        states.forEach((open, index) => {
          if (cards[index].classList.contains('collapsed') === open) cards[index].querySelector('.card-head').click();
        });
      },
      [upperOpen, lowerOpen],
    );
    await this.cards.evaluateAll((cards) =>
      Promise.all(
        cards
          .flatMap((card) => card.getAnimations({ subtree: true }))
          .map((animation) => animation.finished.catch(() => {})),
      ),
    );
  }

  /** Box, margins, padding and head position of both cards, relative to the top of their group. */
  geometry() {
    return this.cards.evaluateAll((cards) =>
      cards.slice(0, 2).map((card) => {
        const rect = card.getBoundingClientRect();
        const head = card.querySelector('.card-head').getBoundingClientRect();
        const style = getComputedStyle(card);
        const origin = card.parentElement.getBoundingClientRect().top;
        return {
          top: rect.top - origin,
          bottom: rect.bottom - origin,
          height: rect.height,
          marginTop: parseFloat(style.marginTop),
          marginBottom: parseFloat(style.marginBottom),
          padding: style.padding,
          headTop: head.top - rect.top,
          headHeight: head.height,
        };
      }),
    );
  }

  /** Whether the group's first and last cards are open, and their vertical margins. */
  edgeMargins() {
    return this.cards.evaluateAll((cards) =>
      [cards[0], cards.at(-1)].map((card) => {
        const style = getComputedStyle(card);
        return {
          open: !card.classList.contains('collapsed'),
          top: parseFloat(style.marginTop),
          bottom: parseFloat(style.marginBottom),
        };
      }),
    );
  }
}

/** Horizontal distance between the step row's log text and its status square. */
function logOffsetFromStatus(row) {
  return row.evaluate(
    (element) =>
      element.querySelector('.logs').getBoundingClientRect().left -
      element.querySelector('.step-head>.scenario-status').getBoundingClientRect().left,
  );
}

/**
 * The lane continuations beside an open step's body: how many there are, how many lanes the card
 * has, and for each whether it spans the whole body with a solid left border.
 */
function continuationsBesideBody(row) {
  return row.evaluate((element) => {
    const body = element.querySelector('.step-body').getBoundingClientRect();
    const columns = Array.from(element.querySelectorAll('.matrix-continuation'));
    return {
      lanes: element.closest('.card').querySelectorAll('.matrix-resource').length,
      continuations: columns.map((column) => {
        const rect = column.getBoundingClientRect();
        return {
          spansBody: rect.top <= body.top && rect.bottom >= body.bottom,
          border: getComputedStyle(column).borderLeftStyle,
        };
      }),
    };
  });
}

/**
 * On an open step: clicks its toggle, pauses the closing animation 80ms in, notes the body
 * height, clicks again to reverse, waits, and reports whether the row is open and interactive.
 */
function stepAfterReversedClose(row) {
  return row.evaluate(async (element) => {
    await element.stepAnimation?.finished;
    const control = element.querySelector('.step-logs-toggle');
    control.click();
    const closing = element.stepAnimation;
    closing.pause();
    closing.currentTime = 80;
    const middleHeight = element.querySelector('.step-body').getBoundingClientRect().height;
    control.click();
    await element.stepAnimation?.finished;
    return { open: element.classList.contains('open'), inert: element.querySelector('.step-body').inert, middleHeight };
  });
}

/** Whether the step row has an animation object, and whether its body is inert. */
function stepMotionState(row) {
  return row.evaluate((element) => ({
    animating: Boolean(element.stepAnimation),
    inert: element.querySelector('.step-body').inert,
  }));
}
