// Page objects for the parts of the report that several specs use.
//
// They only name things (which element is "the card for scenario X") and wrap interactions that
// need care (opening a card waits for its animation; a step row or a resize has its own wait).
// Assertions stay in the specs.
import type { Locator, Page } from '@playwright/test';
import type { CardElement, StepRowElement } from './report-dom.ts';

export class ReportPage {
  readonly page: Page;
  readonly url: string;

  constructor(page: Page, url: string) {
    this.page = page;
    this.url = url;
  }

  /** Titles of the scenario cards currently shown in the Tests view, in page order. */
  visibleScenarioTitles(): Promise<string[]> {
    return this.page.locator('.tests-narrative .card:visible .scenario-title').allTextContents();
  }

  /** The card of the scenario titled exactly `title`. */
  card(title: string): ScenarioCard {
    const titleElement = this.page.locator('.scenario-title', { hasText: exactly(title) });
    return new ScenarioCard(this.page.locator('.card', { has: titleElement }));
  }

  async openCoverageTab(): Promise<void> {
    await this.page.locator('#report-tab-coverage').click();
    await this.page.locator('.coverage-row').first().waitFor();
  }
}

export class ScenarioCard {
  readonly root: Locator;
  readonly head: Locator;

  constructor(root: Locator) {
    this.root = root;
    this.head = root.locator('.card-head');
  }

  isCollapsed(): Promise<boolean> {
    return this.root.evaluate((card) => card.classList.contains('collapsed'));
  }

  /** Expands the card if it is collapsed, and waits until its reveal animation has finished. */
  async open(): Promise<void> {
    if (await this.isCollapsed()) await this.head.click();
    await this.animationsSettled();
  }

  /** Collapses the card if it is open, and waits until its animation has finished. */
  async close(): Promise<void> {
    if (!(await this.isCollapsed())) await this.head.click();
    await this.animationsSettled();
  }

  /** Waits for the card's open/close animation and every step row's expand animation. */
  animationsSettled(): Promise<void> {
    // An animation that is cancelled (because a newer one replaced it) rejects `finished`;
    // that is a normal outcome here, so it counts as settled.
    return this.root.evaluate(async (card: CardElement) => {
      const settled = (animation: Animation | null | undefined) => animation?.finished.catch(() => undefined);
      const rows = [...card.querySelectorAll<StepRowElement>('.step-entry')];
      await Promise.all([settled(card.scenarioAnimation), ...rows.map((row) => settled(row.stepAnimation))]);
    });
  }
}

/** Waits for the step row's expand/collapse animation, if one is running. */
export function stepAnimationSettled(row: Locator): Promise<void> {
  return row.evaluate(async (element: StepRowElement) => {
    await element.stepAnimation?.finished;
  });
}

/** Waits two animation frames, long enough for a resize to be laid out and observed (redrawn by resize observers). */
export function nextFrames(page: Page): Promise<void> {
  return page.evaluate(
    () =>
      new Promise<void>((resolve) =>
        requestAnimationFrame(() => {
          requestAnimationFrame(() => {
            resolve();
          });
        }),
      ),
  );
}

/** A regular expression matching exactly `text`, for Playwright's `hasText`. */
export function exactly(text: string): RegExp {
  return new RegExp(`^${text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`);
}
