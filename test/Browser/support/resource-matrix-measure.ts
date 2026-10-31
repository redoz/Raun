// Measurements of the rendered resource matrix that more than one spec takes.
//
// Every function runs in the page and returns plain numbers or strings; the specs compare them.
// Boxes are border boxes from getBoundingClientRect, in CSS pixels relative to the viewport.
import type { Locator, Page } from '@playwright/test';

/** The top border colours of the lane headings `headers` matches, in order. */
export function laneColors(headers: Locator): Promise<string[]> {
  return headers.evaluateAll((nodes) => nodes.map((node) => getComputedStyle(node).borderTopColor));
}

/** The start of a connection path, "M x y": the y at which the connection starts is group 2. */
export const PATH_START = /^M ([^ ]+) ([^ ]+)/;
/** A straight connection: move, then one horizontal line. */
export const STRAIGHT_PATH = /^M [^ ]+ [^ ]+ H [^ ]+$/;

/** The captured snapshot (data-resource-data) of the focused element; undefined when nothing is focused. */
export const focusedSnapshot = (page: Page): Promise<string | null | undefined> =>
  page.evaluate(() => document.activeElement?.getAttribute('data-resource-data'));
