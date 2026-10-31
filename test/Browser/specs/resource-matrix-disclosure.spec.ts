// Opening and closing: scenario cards (and the spacing between neighbours as they open), and a
// step's evidence (its logs) inside the matrix. Motion must settle cleanly, survive interruptions,
// and step aside for people who ask for reduced motion.
import type { Locator, Page } from '@playwright/test';
import { test, expect, type OpenReport } from '../support/fixtures.ts';
import type { CardElement, StepRowElement } from '../support/report-dom.ts';
import { expectNear } from '../support/layout.ts';
import { stepAnimationSettled, type ScenarioCard } from '../support/report-page.ts';
import { SAMPLE } from '../support/sample-scenarios.ts';
import { MATRIX_VIEWPORT, buildEveryScenario, openEveryScenario, stepRowOf } from '../support/resource-matrix.ts';

test.use({ viewport: MATRIX_VIEWPORT });

/** The travel reminder card, collapsed, after every card has built its rows once. */
async function travelReminderCard(openReport: OpenReport, page: Page): Promise<ScenarioCard> {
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
interface PairState {
  upperOpen: boolean;
  lowerOpen: boolean;
  /** The expected distance between the two cards. */
  gap: number;
}

const PAIR_STATES: PairState[] = [
  { upperOpen: false, lowerOpen: false, gap: 0 },
  { upperOpen: true, lowerOpen: false, gap: 8 },
  { upperOpen: false, lowerOpen: true, gap: 8 },
  { upperOpen: true, lowerOpen: true, gap: 16 },
];

/** The first group with two cards in a row, with every card on the page open first. */
async function neighbours(openReport: OpenReport, page: Page): Promise<NeighborCards> {
  await openReport();
  await openEveryScenario(page);
  return new NeighborCards(
    page
      .locator('.group')
      .filter({ has: page.locator('.card + .card') })
      .first(),
  );
}

async function expectPairSpacing(
  pair: NeighborCards,
  { upperOpen, lowerOpen, gap }: PairState,
  collapsed: CardGeometry[],
): Promise<void> {
  await pair.setOpen(upperOpen, lowerOpen);
  const geometry = await pair.geometry();
  const state = JSON.stringify({ upperOpen, lowerOpen, geometry });
  expectNear(geometry[1].top - geometry[0].bottom, gap, { under: 1 }, `scenario margins add up: ${state}`);
  for (const [index, open] of [upperOpen, lowerOpen].entries()) {
    expect(geometry[index].marginTop).toBe(open ? 8 : 0);
    expect(geometry[index].marginBottom).toBe(open ? 8 : 0);
    if (open) continue;
    for (const property of ['height', 'padding', 'headTop', 'headHeight'] as const) {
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
const wrapUpperTitle = (pair: NeighborCards): Promise<void> =>
  pair.upper.locator('.scenario-title').evaluate((title) => {
    title.textContent =
      'A wrapped scenario title that remains stable when the neighboring scenario is expanded or collapsed';
  });

// At 560px the upper card's title wraps; at 1600px the cards keep the sample's titles.
const NEIGHBOUR_WIDTHS: { width: number; prepare: (pair: NeighborCards) => Promise<void> }[] = [
  { width: 1600, prepare: () => Promise.resolve() },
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
    for (const key of ['top', 'bottom', 'body'] as const) {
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
async function firstStepWithEvidence(
  openReport: OpenReport,
): Promise<{ card: ScenarioCard; toggle: Locator; row: Locator }> {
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

// Each page.evaluate callback is sent to the page on its own and cannot call a helper defined
// here, so the callbacks that look up several elements each define their own `find`.

interface OpenCloseRoundTrip {
  animatedOpen: boolean;
  animatedClose: boolean;
  expandedHeight: number;
  closedHeight: number;
}

/**
 * Opens the collapsed card and closes it again by clicking its head, noting whether each click
 * started an animation and the height of the revealed body once each one finished.
 */
function scenarioOpenCloseRoundTrip(card: Locator): Promise<OpenCloseRoundTrip> {
  return card.evaluate(async (element: CardElement) => {
    const find = (selector: string): HTMLElement => {
      const found = element.querySelector<HTMLElement>(selector);
      if (!found) throw new Error(`the card has no ${selector}`);
      return found;
    };
    const head = find('.card-head');
    const revealHeight = () => find('.scenario-reveal').getBoundingClientRect().height;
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
function scenarioOpenCloseImmediately(
  card: Locator,
): Promise<{ animation: boolean; expandedHeight: number; closedHeight: number }> {
  return card.evaluate((element: CardElement) => {
    const find = (selector: string): HTMLElement => {
      const found = element.querySelector<HTMLElement>(selector);
      if (!found) throw new Error(`the card has no ${selector}`);
      return found;
    };
    const head = find('.card-head');
    const revealHeight = () => find('.scenario-reveal').getBoundingClientRect().height;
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
function stateAfterRapidToggles(
  card: Locator,
): Promise<{ collapsed: boolean; animating: boolean; revealHeight: number }> {
  return card.evaluate(async (element: CardElement) => {
    const find = (selector: string): HTMLElement => {
      const found = element.querySelector<HTMLElement>(selector);
      if (!found) throw new Error(`the card has no ${selector}`);
      return found;
    };
    const head = find('.card-head');
    const pause = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
    head.click();
    await pause(30);
    head.click();
    await pause(20);
    head.click();
    if (element.scenarioAnimation) await element.scenarioAnimation.finished;
    const settled = {
      collapsed: element.classList.contains('collapsed'),
      animating: element.classList.contains('is-animating'),
      revealHeight: find('.scenario-reveal').getBoundingClientRect().height,
    };
    head.click();
    if (element.scenarioAnimation) await element.scenarioAnimation.finished;
    return settled;
  });
}

interface CardMargins {
  top: number;
  bottom: number;
  /** Height of the revealed body. */
  body: number;
}

interface MarginsThroughDisclosure {
  start: CardMargins;
  middle: CardMargins;
  reversed: CardMargins;
  end: CardMargins;
  stale: boolean;
}

/**
 * Margins and body height of a collapsed card while it opens and closes, by pausing its
 * animations: at the start of opening, 80ms into it, at the start of the reversal that a second
 * click makes, and after the reversal finished; plus whether any animation state was left behind.
 */
function marginsThroughDisclosure(card: Locator): Promise<MarginsThroughDisclosure> {
  return card.evaluate(async (element: CardElement) => {
    const find = (selector: string): HTMLElement => {
      const found = element.querySelector<HTMLElement>(selector);
      if (!found) throw new Error(`the card has no ${selector}`);
      return found;
    };
    const runningAnimation = (): Animation => {
      if (!element.scenarioAnimation) throw new Error('clicking the card head started no animation');
      return element.scenarioAnimation;
    };
    const head = find('.card-head');
    const measure = () => {
      const style = getComputedStyle(element);
      return {
        top: parseFloat(style.marginTop),
        bottom: parseFloat(style.marginBottom),
        body: find('.scenario-reveal').getBoundingClientRect().height,
      };
    };
    head.click();
    const opening = runningAnimation();
    opening.pause();
    opening.currentTime = 0;
    const start = measure();
    opening.currentTime = 80;
    const middle = measure();
    head.click();
    const closing = runningAnimation();
    closing.pause();
    closing.currentTime = 0;
    const reversed = measure();
    closing.play();
    await closing.finished;
    const stale = element.classList.contains('is-animating') || Boolean(element.scenarioAnimation);
    return { start, middle, reversed, end: measure(), stale };
  });
}

interface CardGeometry {
  top: number;
  bottom: number;
  height: number;
  marginTop: number;
  marginBottom: number;
  padding: string;
  headTop: number;
  headHeight: number;
}

/** The two cards of `group` that neighbour each other first, and their spacing. */
class NeighborCards {
  readonly cards: Locator;
  readonly upper: Locator;
  readonly lower: Locator;

  constructor(group: Locator) {
    this.cards = group.locator('.card');
    this.upper = this.cards.nth(0);
    this.lower = this.cards.nth(1);
  }

  /** Opens or closes the first two cards (true = open) and waits for every animation in the group. */
  async setOpen(upperOpen: boolean, lowerOpen: boolean): Promise<void> {
    await this.cards.evaluateAll(
      (cards, states) => {
        states.forEach((open, index) => {
          const card = cards[index];
          if (card.classList.contains('collapsed') !== open) return;
          const head = card.querySelector<HTMLElement>('.card-head');
          if (!head) throw new Error('a card without a head');
          head.click();
        });
      },
      [upperOpen, lowerOpen],
    );
    await this.cards.evaluateAll((cards) =>
      Promise.all(
        cards
          .flatMap((card) => card.getAnimations({ subtree: true }))
          .map((animation) => animation.finished.catch(() => undefined)),
      ),
    );
  }

  /** Box, margins, padding and head position of both cards, relative to the top of their group. */
  geometry(): Promise<CardGeometry[]> {
    return this.cards.evaluateAll((cards) =>
      cards.slice(0, 2).map((card) => {
        const headElement = card.querySelector('.card-head');
        if (!headElement || !card.parentElement) throw new Error('a card without a head or a group');
        const rect = card.getBoundingClientRect();
        const head = headElement.getBoundingClientRect();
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
  edgeMargins(): Promise<{ open: boolean; top: number; bottom: number }[]> {
    return this.cards.evaluateAll((cards) =>
      [cards.at(0), cards.at(-1)].map((card) => {
        if (!card) throw new Error('the group has no cards');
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
function logOffsetFromStatus(row: Locator): Promise<number> {
  return row.evaluate((element) => {
    const logs = element.querySelector('.logs');
    const status = element.querySelector('.step-head>.scenario-status');
    if (!logs || !status) throw new Error('the step row has no logs or no status square');
    return logs.getBoundingClientRect().left - status.getBoundingClientRect().left;
  });
}

interface ContinuationsBesideBody {
  lanes: number;
  continuations: { spansBody: boolean; border: string }[];
}

/**
 * The lane continuations beside an open step's body: how many there are, how many lanes the card
 * has, and for each whether it spans the whole body with a solid left border.
 */
function continuationsBesideBody(row: Locator): Promise<ContinuationsBesideBody> {
  return row.evaluate((element) => {
    const bodyElement = element.querySelector('.step-body');
    const card = element.closest('.card');
    if (!bodyElement || !card) throw new Error('the step row has no body or is outside a card');
    const body = bodyElement.getBoundingClientRect();
    const columns = Array.from(element.querySelectorAll('.matrix-continuation'));
    return {
      lanes: card.querySelectorAll('.matrix-resource').length,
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
function stepAfterReversedClose(row: Locator): Promise<{ open: boolean; inert: boolean; middleHeight: number }> {
  return row.evaluate(async (element: StepRowElement) => {
    const body = (): HTMLElement => {
      const found = element.querySelector<HTMLElement>('.step-body');
      if (!found) throw new Error('the step row has no body');
      return found;
    };
    await element.stepAnimation?.finished;
    const control = element.querySelector<HTMLElement>('.step-logs-toggle');
    if (!control) throw new Error('the step row has no logs toggle');
    control.click();
    const closing = element.stepAnimation;
    if (!closing) throw new Error('closing the step started no animation');
    closing.pause();
    closing.currentTime = 80;
    const middleHeight = body().getBoundingClientRect().height;
    control.click();
    await element.stepAnimation?.finished;
    return { open: element.classList.contains('open'), inert: body().inert, middleHeight };
  });
}

/** Whether the step row has an animation object, and whether its body is inert. */
function stepMotionState(row: Locator): Promise<{ animating: boolean; inert: boolean }> {
  return row.evaluate((element: StepRowElement) => {
    const body = element.querySelector<HTMLElement>('.step-body');
    if (!body) throw new Error('the step row has no body');
    return { animating: Boolean(element.stepAnimation), inert: body.inert };
  });
}
