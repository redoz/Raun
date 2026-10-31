// Code identifiers: a scenario's method name and its class's type name, linked to their source.
// They stay hidden so titles read as prose, and fly out beside the title on hover or focus.
const { test, expect } = require('../support/fixtures');
const { box } = require('../support/layout');
const { WIDE_VIEWPORT, SOURCE_URLS, sourceLinkFixture } = require('../support/resource-matrix');
const {
  identifierOpacity,
  settledIdentifierOpacity,
  identifierStyles,
  translation,
  identifierPlacement,
} = require('../support/resource-matrix-measure');

test.use({ viewport: WIDE_VIEWPORT });

/** The travel reminder with source links, the pointer parked in the corner, every identifier hidden. */
async function openWithSourceLinks(openReport, sample, page) {
  await openReport({ model: sourceLinkFixture(sample), name: 'source-links' });
  await page.mouse.move(0, 0);
  await expect
    .poll(async () => (await identifierStyles(page)).every((identifier) => identifier.opacity === '0'))
    .toBe(true);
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
async function expectBesideLabel(owner, labelSelector) {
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

  for (const identifier of await identifierStyles(page)) {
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
    await head.closest('.card').scenarioAnimation?.finished.catch(() => {});
  });
  expect(await settledIdentifierOpacity(scenarioHead), 'pointer focus on the row').toBe('0');
});

test('only the group title, not the empty space beside it, reveals the type name', async ({
  openReport,
  sample,
  page,
}) => {
  const { groupHeading } = await openWithSourceLinks(openReport, sample, page);
  const headingBox = await groupHeading.boundingBox();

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

  const title = await scenarioHead.locator('.scenario-title').boundingBox();
  await page.mouse.move(title.x + title.width / 2, title.y - 3);
  expect(await settledIdentifierOpacity(scenarioHead), 'a forgiving hover margin above the title').toBe('1');
  await page.mouse.move(title.x + title.width + 3, title.y + title.height / 2);
  expect(await settledIdentifierOpacity(scenarioHead), 'between the title and its source link').toBe('1');
  await methodLink.hover();
  expect(await settledIdentifierOpacity(scenarioHead), 'on the source link').toBe('1');
  const link = await methodLink.boundingBox();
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
  const cardClass = await page.locator('.card').getAttribute('class');
  await page.route('https://github.com/example/repo/**', (route) =>
    route.fulfill({ status: 200, contentType: 'text/plain', body: 'Source link navigation test' }),
  );

  const popup = page.waitForEvent('popup');
  await methodLink.click();
  const sourceTab = await popup;
  await sourceTab.waitForLoadState();

  expect(sourceTab.url(), 'method links navigate to the selected source line').toBe(SOURCE_URLS.method);
  expect(
    await page.locator('.card').getAttribute('class'),
    'following a source link does not toggle the scenario',
  ).toBe(cardClass);
  await sourceTab.close();
});
