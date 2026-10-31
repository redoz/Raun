// Page objects for the parts of the report that several specs use.
//
// They only name things (which element is "the card for scenario X") and wrap interactions that
// need care (opening a card waits for its animation; a step row or a resize has its own wait).
// Assertions stay in the specs.

class ReportPage {
  constructor(page, url) {
    this.page = page;
    this.url = url;
  }

  /** Titles of the scenario cards currently shown in the Tests view, in page order. */
  visibleScenarioTitles() {
    return this.page.locator('.tests-narrative .card:visible .scenario-title').allTextContents();
  }

  /** The card of the scenario titled exactly `title`. */
  card(title) {
    const titleElement = this.page.locator('.scenario-title', { hasText: exactly(title) });
    return new ScenarioCard(this.page.locator('.card', { has: titleElement }));
  }

  async openCoverageTab() {
    await this.page.locator('#report-tab-coverage').click();
    await this.page.locator('.coverage-row').first().waitFor();
  }
}

class ScenarioCard {
  constructor(root) {
    this.root = root;
    this.head = root.locator('.card-head');
  }

  isCollapsed() {
    return this.root.evaluate((card) => card.classList.contains('collapsed'));
  }

  /** Expands the card if it is collapsed, and waits until its reveal animation has finished. */
  async open() {
    if (await this.isCollapsed()) await this.head.click();
    await this.animationsSettled();
  }

  /** Collapses the card if it is open, and waits until its animation has finished. */
  async close() {
    if (!(await this.isCollapsed())) await this.head.click();
    await this.animationsSettled();
  }

  /** Waits for the card's open/close animation and every step row's expand animation. */
  animationsSettled() {
    // An animation that is cancelled (because a newer one replaced it) rejects `finished`;
    // that is a normal outcome here, so it counts as settled.
    return this.root.evaluate(async (card) => {
      const settled = (animation) => animation?.finished.catch(() => {});
      const rows = [...card.querySelectorAll('.step-entry')];
      await Promise.all([settled(card.scenarioAnimation), ...rows.map((row) => settled(row.stepAnimation))]);
    });
  }
}

/** Waits for the step row's expand/collapse animation, if one is running. */
function stepAnimationSettled(row) {
  return row.evaluate(async (element) => {
    await element.stepAnimation?.finished;
  });
}

/** Waits two animation frames, long enough for a resize to be laid out and observed (redrawn by resize observers). */
const nextFrames = (page) =>
  page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))));

/** A regular expression matching exactly `text`, for Playwright's `hasText`. */
function exactly(text) {
  return new RegExp(`^${text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`);
}

module.exports = { ReportPage, ScenarioCard, exactly, stepAnimationSettled, nextFrames };
