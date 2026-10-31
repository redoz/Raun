// Measuring the rendered report.
//
// Positions are border boxes in CSS pixels relative to the viewport, as getBoundingClientRect
// reports them. Sub-pixel rounding differs between machines, so comparisons take a tolerance.
import { expect, type Locator, type Page } from '@playwright/test';

export interface Box {
  left: number;
  top: number;
  right: number;
  bottom: number;
  width: number;
  height: number;
}

/** The border box of the one element `locator` matches. */
export function box(locator: Locator): Promise<Box> {
  return locator.evaluate((element) => {
    const { left, top, right, bottom, width, height } = element.getBoundingClientRect();
    return { left, top, right, bottom, width, height };
  });
}

/** The border boxes of every element `locator` matches, in document order. */
export function boxes(locator: Locator): Promise<Box[]> {
  return locator.evaluateAll((elements) =>
    elements.map((element) => {
      const { left, top, right, bottom, width, height } = element.getBoundingClientRect();
      return { left, top, right, bottom, width, height };
    }),
  );
}

/** Computed style values of the one element `locator` matches, keyed by CSS property name. */
export function styleOf<Name extends string>(locator: Locator, ...properties: Name[]): Promise<Record<Name, string>> {
  return locator.evaluate((element, names) => {
    const style = getComputedStyle(element);
    return Object.fromEntries(names.map((name) => [name, style.getPropertyValue(name)])) as Record<Name, string>;
  }, properties);
}

/**
 * How close is close enough:
 *   { within: n }  |actual - expected| <= n
 *   { under: n }   |actual - expected| <  n   (strict; the bound itself fails)
 */
export type Tolerance = { within: number } | { under: number };

/** Asserts that `actual` is close to `expected`, by `tolerance`. */
export function expectNear(actual: number, expected: number, tolerance: Tolerance, message?: string): void {
  const distance = Math.abs(actual - expected);
  const bound = 'within' in tolerance ? `at most ${tolerance.within}` : `less than ${tolerance.under}`;
  const detail = `${actual} should be ${bound} from ${expected}`;
  const label = message ? `${message}: ${detail}` : detail;
  if ('within' in tolerance) expect(distance, label).toBeLessThanOrEqual(tolerance.within);
  else expect(distance, label).toBeLessThan(tolerance.under);
}

/** Asserts the page cannot be scrolled sideways (no element pokes out of the viewport). */
export async function expectNoHorizontalPageScroll(page: Page): Promise<void> {
  const { scrollWidth, viewportWidth } = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    viewportWidth: window.innerWidth,
  }));
  expect(scrollWidth, 'page width must fit the viewport').toBeLessThanOrEqual(viewportWidth);
}
