// Measuring the rendered report.
//
// Positions are border boxes in CSS pixels relative to the viewport, as getBoundingClientRect
// reports them. Sub-pixel rounding differs between machines, so comparisons take a tolerance.
const { expect } = require('@playwright/test');

/** The border box of the one element `locator` matches. */
function box(locator) {
  return locator.evaluate((element) => {
    const { left, top, right, bottom, width, height } = element.getBoundingClientRect();
    return { left, top, right, bottom, width, height };
  });
}

/** The border boxes of every element `locator` matches, in document order. */
function boxes(locator) {
  return locator.evaluateAll((elements) =>
    elements.map((element) => {
      const { left, top, right, bottom, width, height } = element.getBoundingClientRect();
      return { left, top, right, bottom, width, height };
    }),
  );
}

/** Computed style values of the one element `locator` matches, keyed by CSS property name. */
function styleOf(locator, ...properties) {
  return locator.evaluate((element, names) => {
    const style = getComputedStyle(element);
    return Object.fromEntries(names.map((name) => [name, style.getPropertyValue(name)]));
  }, properties);
}

/**
 * Asserts that `actual` is close to `expected`. Pass exactly one bound:
 *   { within: n }  |actual - expected| <= n
 *   { under: n }   |actual - expected| <  n   (strict; the bound itself fails)
 */
function expectNear(actual, expected, { within, under }, message) {
  if ((within === undefined) === (under === undefined))
    throw new Error('expectNear takes exactly one of within, under');
  const distance = Math.abs(actual - expected);
  const bound = within === undefined ? `less than ${under}` : `at most ${within}`;
  const detail = `${actual} should be ${bound} from ${expected}`;
  const label = message ? `${message}: ${detail}` : detail;
  if (within === undefined) expect(distance, label).toBeLessThan(under);
  else expect(distance, label).toBeLessThanOrEqual(within);
}

/** Asserts the page cannot be scrolled sideways (no element pokes out of the viewport). */
async function expectNoHorizontalPageScroll(page) {
  const { scrollWidth, viewportWidth } = await page.evaluate(() => ({
    scrollWidth: document.scrollingElement.scrollWidth,
    viewportWidth: window.innerWidth,
  }));
  expect(scrollWidth, 'page width must fit the viewport').toBeLessThanOrEqual(viewportWidth);
}

module.exports = { box, boxes, styleOf, expectNear, expectNoHorizontalPageScroll };
