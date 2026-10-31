// Measurements of the rendered resource matrix that more than one spec takes.
//
// Every function runs in the page and returns plain numbers or strings; the specs compare them.
// Boxes are border boxes from getBoundingClientRect, in CSS pixels relative to the viewport.

/** The top border colours of the lane headings `headers` matches, in order. */
function laneColors(headers) {
  return headers.evaluateAll((nodes) => nodes.map((node) => getComputedStyle(node).borderTopColor));
}

/** The start of a connection path, "M x y": the y at which the connection starts is group 2. */
const PATH_START = /^M ([^ ]+) ([^ ]+)/;
/** A straight connection: move, then one horizontal line. */
const STRAIGHT_PATH = /^M [^ ]+ [^ ]+ H [^ ]+$/;

/** The captured snapshot (data-resource-data) of the focused element. */
const focusedSnapshot = (page) => page.evaluate(() => document.activeElement?.getAttribute('data-resource-data'));

module.exports = { laneColors, PATH_START, STRAIGHT_PATH, focusedSnapshot };
