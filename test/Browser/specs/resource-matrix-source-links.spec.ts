// Code identifiers: a scenario's method name and its class's type name, linked to their source.
// They stay hidden so titles read as prose, and fly out beside the title on hover or focus.
import type { Locator, Page } from '@playwright/test';
import { test, expect, type OpenReport } from '../support/fixtures.ts';
import type { CardElement } from '../support/report-dom.ts';
import type { ReportModel } from '../support/report-model.ts';
import { box } from '../support/layout.ts';
import { SAMPLE } from '../support/sample-scenarios.ts';
import { WIDE_VIEWPORT, defined, onlyScenario } from '../support/resource-matrix.ts';

test.use({ viewport: WIDE_VIEWPORT });

/** The travel reminder with source links, the pointer parked in the corner, every identifier hidden. */
interface SourceLinkParts {
  groupHeading: Locator;
  scenarioHead: Locator;
  classLink: Locator;
  methodLink: Locator;
}

async function openWithSourceLinks(openReport: OpenReport, sample: ReportModel, page: Page): Promise<SourceLinkParts> {
  await openReport({ model: sourceLinkFixture(sample), name: 'source-links' });
  await page.mouse.move(0, 0);
  await expect
    .poll(async () => (await identifierStyles(page)).map((identifier) => identifier.opacity), 'every identifier hides')
    .toEqual(['0', '0']);
  const groupHeading = page.locator('.tests-class-name');
  const scenarioHead = page.locator('.card-head');
  return {
    groupHeading,
    scenarioHead,
    classLink: groupHeading.locator('a.group-type'),
    methodLink: scenarioHead.locator('a.scenario-method'),
  };
}

/** The identifier ends after its label and is centred on it, with a link tall enough to hit. */
async function expectBesideLabel(owner: Locator, labelSelector: string): Promise<void> {
  const placement = await identifierPlacement(owner, labelSelector);
  const detail = JSON.stringify(placement);
  expect(placement.gap, `code identifiers start after the title: ${detail}`).toBeGreaterThanOrEqual(4);
  expect(Math.abs(placement.centerOffset), `identifiers are vertically centred: ${detail}`).toBeLessThan(1);
  expect(Math.abs(placement.textCenterOffset), `code text is centred: ${detail}`).toBeLessThan(1);
  expect(placement.linkHeight, `the link has a larger hit area: ${detail}`).toBeGreaterThanOrEqual(22);
}

test('the method and class links point at their source lines', async ({ openReport, sample, page }) => {
  const { classLink, methodLink } = await openWithSourceLinks(openReport, sample, page);

  await expect(classLink).toHaveAttribute('href', SOURCE_URLS.type);
  await expect(methodLink).toHaveAttribute('href', SOURCE_URLS.method);
});

test('code identifiers are hidden 10.5px italic monospace, waiting to slide in from the left', async ({
  openReport,
  sample,
  page,
}) => {
  const { methodLink } = await openWithSourceLinks(openReport, sample, page);

  const identifiers = await identifierStyles(page);
  expect(identifiers, 'the class and the method identifier').toHaveLength(2);
  for (const identifier of identifiers) {
    // The lane captions are set in the monospace face; identifiers share it.
    expect(identifier).toMatchObject({ opacity: '0', fontStyle: 'italic', fontSize: '10.5px' });
    expect(identifier.fontFamily).toBe(identifier.captionFont);
  }
  const slide = await translation(methodLink);
  expect(slide.x, 'hidden identifiers start to the left').toBeLessThan(0);
  expect(slide.y, 'and slide horizontally').toBe(0);
});

test("hovering a scenario's timing, or clicking its row, does not reveal the method name", async ({
  openReport,
  sample,
  page,
}) => {
  const { scenarioHead } = await openWithSourceLinks(openReport, sample, page);

  await scenarioHead.locator('.dur').hover();
  expect(await settledIdentifierOpacity(scenarioHead), 'hovering the timing').toBe('0');
  await scenarioHead.locator('.dur').click();
  await scenarioHead.evaluate(async (head) => {
    await head.closest<CardElement>('.card')?.scenarioAnimation?.finished.catch(() => undefined);
  });
  expect(await settledIdentifierOpacity(scenarioHead), 'pointer focus on the row').toBe('0');
});

test('only the group title, not the empty space beside it, reveals the type name', async ({
  openReport,
  sample,
  page,
}) => {
  const { groupHeading } = await openWithSourceLinks(openReport, sample, page);
  const headingBox = await boundingBoxOf(groupHeading);

  await groupHeading.hover({ position: { x: headingBox.width - 2, y: headingBox.height / 2 } });
  expect(await settledIdentifierOpacity(groupHeading), 'empty heading space').toBe('0');
  await groupHeading.locator('.tests-class-label').hover();
  expect(await settledIdentifierOpacity(groupHeading), 'the group title').toBe('1');
});

test('hovering the scenario title reveals the method link beside it, and the pointer can reach it', async ({
  openReport,
  sample,
  page,
}) => {
  const { scenarioHead, methodLink } = await openWithSourceLinks(openReport, sample, page);
  const headSize = async () => {
    const { width, height } = await box(scenarioHead);
    return { width, height };
  };
  const sizeBefore = await headSize();

  await scenarioHead.locator('.scenario-title').hover();
  await expect.poll(() => identifierOpacity(scenarioHead)).toBe('1');
  await expectBesideLabel(scenarioHead, '.scenario-title');

  const title = await boundingBoxOf(scenarioHead.locator('.scenario-title'));
  await page.mouse.move(title.x + title.width / 2, title.y - 3);
  expect(await settledIdentifierOpacity(scenarioHead), 'a forgiving hover margin above the title').toBe('1');
  await page.mouse.move(title.x + title.width + 3, title.y + title.height / 2);
  expect(await settledIdentifierOpacity(scenarioHead), 'between the title and its source link').toBe('1');
  await methodLink.hover();
  expect(await settledIdentifierOpacity(scenarioHead), 'on the source link').toBe('1');
  const link = await boundingBoxOf(methodLink);
  await page.mouse.move(link.x + link.width / 2, link.y + 2);
  expect(await settledIdentifierOpacity(scenarioHead), 'in the padding above the source name').toBe('1');
  expect(await headSize(), 'revealing method names does not change layout').toEqual(sizeBefore);

  await page.mouse.move(0, 0);
  expect(await settledIdentifierOpacity(scenarioHead), 'leaving title and link hides the flyout').toBe('0');
});

test('keyboard focus reveals the method and type links', async ({ openReport, sample, page }) => {
  const { scenarioHead, groupHeading } = await openWithSourceLinks(openReport, sample, page);

  await page.keyboard.press('Tab');
  await scenarioHead.focus();
  expect(await settledIdentifierOpacity(scenarioHead)).toBe('1');

  await groupHeading.focus();
  await expect.poll(() => identifierOpacity(groupHeading)).toBe('1');
  await expectBesideLabel(groupHeading, '.tests-class-label');
});

test('the method link opens its source in a new tab without toggling the scenario', async ({
  openReport,
  sample,
  page,
}) => {
  const { scenarioHead, methodLink } = await openWithSourceLinks(openReport, sample, page);
  await expect(methodLink, 'source navigation keeps the report open').toHaveAttribute('target', '_blank');
  await methodLink.focus();
  await expect.poll(() => identifierOpacity(scenarioHead)).toBe('1');
  const cardClass = await page.locator('.card').evaluate((card) => card.getAttribute('class') ?? '');
  await page.route('https://github.com/example/repo/**', (route) =>
    route.fulfill({ status: 200, contentType: 'text/plain', body: 'Source link navigation test' }),
  );

  const popup = page.waitForEvent('popup');
  await methodLink.click();
  const sourceTab = await popup;
  await sourceTab.waitForLoadState();

  expect(sourceTab.url(), 'method links navigate to the selected source line').toBe(SOURCE_URLS.method);
  await expect(page.locator('.card'), 'following a source link does not toggle the scenario').toHaveAttribute(
    'class',
    cardClass,
  );
  await sourceTab.close();
});

// ---------------------------------------------------------------------------------------------
// Measurements used only by this file. Each runs in the page and returns plain numbers or strings.

/** The current opacity of the code identifier (.report-meta) inside `owner`. */
const identifierOpacity = (owner: Locator): Promise<string> =>
  owner.locator('.report-meta').evaluate((node) => getComputedStyle(node).opacity);

/** The identifier's opacity once its running animations (a fade in or out) have finished. */
const settledIdentifierOpacity = (owner: Locator): Promise<string> =>
  owner.locator('.report-meta').evaluate(async (node) => {
    await Promise.all(
      node.getAnimations({ subtree: true }).map((animation) => animation.finished.catch(() => undefined)),
    );
    return getComputedStyle(node).opacity;
  });

/** Opacity, font style, size and family of every code identifier, and the lane caption's font family. */
interface IdentifierStyle {
  opacity: string;
  fontStyle: string;
  fontSize: string;
  fontFamily: string;
  /** The font family of the first lane caption. */
  captionFont: string;
}

function identifierStyles(page: Page): Promise<IdentifierStyle[]> {
  return page.locator('.report-meta').evaluateAll((nodes) => {
    const caption = document.querySelector('.matrix-resource small');
    if (!caption) throw new Error('the report has no lane caption');
    const captionFont = getComputedStyle(caption).fontFamily;
    return nodes.map((node) => {
      const style = getComputedStyle(node);
      return {
        opacity: style.opacity,
        fontStyle: style.fontStyle,
        fontSize: style.fontSize,
        fontFamily: style.fontFamily,
        captionFont,
      };
    });
  });
}

/** The x and y translation of the element's transform. */
const translation = (locator: Locator): Promise<{ x: number; y: number }> =>
  locator.evaluate((node) => {
    const matrix = new DOMMatrix(getComputedStyle(node).transform);
    return { x: matrix.m41, y: matrix.m42 };
  });

/**
 * Where a revealed identifier sits beside the label `labelSelector` inside `owner`: the gap from the
 * label's end to the identifier's text (after its left padding), the vertical offset between the
 * centres of their boxes and of their text, and the height of the identifier's link.
 */
interface IdentifierPlacement {
  gap: number;
  centerOffset: number;
  textCenterOffset: number;
  linkHeight: number;
}

function identifierPlacement(owner: Locator, labelSelector: string): Promise<IdentifierPlacement> {
  return owner.evaluate((node, selector) => {
    const find = (within: string): Element => {
      const element = node.querySelector(within);
      if (!element) throw new Error(`no ${within} beside the label`);
      return element;
    };
    const textBox = (element: Element) => {
      const range = document.createRange();
      range.selectNodeContents(element);
      return range.getBoundingClientRect();
    };
    const meta = find('.report-meta');
    const label = find(selector).getBoundingClientRect();
    const metaBox = meta.getBoundingClientRect();
    const labelText = textBox(find(selector));
    const codeText = textBox(find('.report-meta [dir=ltr]'));
    return {
      gap: metaBox.left + parseFloat(getComputedStyle(meta).paddingLeft) - label.right,
      centerOffset: (metaBox.top + metaBox.bottom - label.top - label.bottom) / 2,
      textCenterOffset: (codeText.top + codeText.bottom - labelText.top - labelText.bottom) / 2,
      linkHeight: find('.report-meta>.leading-ellipsis').getBoundingClientRect().height,
    };
  }, labelSelector);
}

// ---------------------------------------------------------------------------------------------
// Fixtures used only by this file. Each changes the test's own copy of the sample model in place
// and returns it (with anything else its comment names).

const SOURCE_URLS = {
  method: 'https://github.com/example/repo/blob/abc123/tests/Booking.cs#L42',
  type: 'https://github.com/example/repo/blob/abc123/tests/Booking.cs#L12',
};

/** The travel reminder alone, with source links for its method and class (the sample has none). */
function sourceLinkFixture(model: ReportModel): ReportModel {
  const scenario = defined(onlyScenario(model, SAMPLE.travelReminder).scenarios[0], 'the travel reminder');
  scenario.sourceUrl = SOURCE_URLS.method;
  scenario.typeSourceUrl = SOURCE_URLS.type;
  return model;
}

/** The bounding box of the one element `locator` matches; throws when it is not visible. */
async function boundingBoxOf(locator: Locator): Promise<{ x: number; y: number; width: number; height: number }> {
  const found = await locator.boundingBox();
  if (!found) throw new Error(`${locator.toString()} is not visible, so it has no bounding box`);
  return found;
}
