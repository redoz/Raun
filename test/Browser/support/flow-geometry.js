// Measurements of a scenario's step flow: branch indentation, timing strips and join guides.
//
// Each function runs in the page and returns plain numbers or flags; the specs decide what is
// right. Positions are viewport CSS pixels (getBoundingClientRect), like support/layout.js.

/** Pixels each branch level indents its rows. */
const INDENT_PER_DEPTH = 12;

/**
 * For every visible step title row: its branch depth, the left edge of its status mark, of its
 * first control and of its fold chevron (null when it has none), and the gap from the status mark
 * to the start of the title text.
 */
function stepIndentation(page) {
  return page.locator('.step-head').evaluateAll((heads) =>
    heads.flatMap((head) => {
      const mark = head.querySelector('.scenario-status');
      const title = head.querySelector('.dn');
      const chevron = head.querySelector('.flow-condition-toggle');
      if (!head.getBoundingClientRect().height || getComputedStyle(mark).visibility === 'hidden') return [];
      const markBox = mark.getBoundingClientRect();
      const titleTextLeft = title.getBoundingClientRect().left + parseFloat(getComputedStyle(title).paddingLeft);
      return [
        {
          depth: Number(head.parentElement.style.getPropertyValue('--step-flow-depth') || 0),
          left: markBox.left,
          controlLeft: head.firstElementChild.getBoundingClientRect().left,
          chevronLeft: chevron?.getBoundingClientRect().left ?? null,
          gap: titleTextLeft - markBox.right,
        },
      ];
    }),
  );
}

/** For every branch heading with a visible toggle: its depth and the toggle's left edge. */
function branchHeadingIndentation(page) {
  return page.locator('.flow-branch').evaluateAll((branches) =>
    branches.flatMap((branch) => {
      const toggle = branch.querySelector(':scope > .flow-heading .flow-toggle');
      if (!toggle?.getBoundingClientRect().height) return [];
      return [
        { depth: Number(branch.style.getPropertyValue('--flow-depth')), left: toggle.getBoundingClientRect().left },
      ];
    }),
  );
}

/**
 * Step ids of the visible title rows whose timing track does not exactly cover the row's
 * background (within 1px on each edge). Empty when every row is covered.
 */
function rowsWhereTimingMissesTheBackground(page) {
  return page.locator('.step-head').evaluateAll((heads) => {
    const near = (a, b) => Math.abs(a - b) < 1;
    const covered = (head) => {
      const row = head.getBoundingClientRect();
      const entry = head.parentElement;
      const outer = entry.getBoundingClientRect();
      const track = entry.querySelector('.gantt-track')?.getBoundingClientRect();
      if (!track) return false;
      // Outside the resource matrix the whole padded entry is the background. Its bottom is the
      // entry's (above the border) unless details follow the title: an open body, notes, or
      // listed prerequisites; then the background stops with the title row.
      const padded = !entry.classList.contains('matrix-row');
      const details = entry.matches('.open,:has(>.step-notes),:has(>.step-prerequisites:not([hidden]))');
      const top = padded ? outer.top : row.top;
      const bottom =
        padded && !details ? outer.bottom - parseFloat(getComputedStyle(entry).borderBottomWidth) : row.bottom;
      return (
        near(track.left, row.left) && near(track.right, row.right) && near(track.top, top) && near(track.bottom, bottom)
      );
    };
    return heads
      .filter((head) => head.getBoundingClientRect().height > 0)
      .filter((head) => !covered(head))
      .map((head) => head.parentElement.dataset.step);
  });
}

/**
 * Step ids of the visible title rows whose timing track reaches past the left edge of the row's
 * first resource-matrix cell (0.1px tolerance). Empty when timing always stops before the matrix.
 */
function rowsWhereTimingRunsIntoTheMatrix(page) {
  return page.locator('.step-head').evaluateAll((heads) => {
    const stopsBeforeMatrix = (entry) => {
      const track = entry.querySelector('.gantt-track').getBoundingClientRect();
      const firstCell = [...entry.querySelectorAll('.matrix-cell,.matrix-summary-cell')]
        .map((cell) => cell.getBoundingClientRect())
        .find((cell) => cell.width > 0);
      return track.right <= firstCell.left + 0.1;
    };
    return heads
      .filter((head) => head.getBoundingClientRect().height > 0)
      .filter((head) => !stopsBeforeMatrix(head.parentElement))
      .map((head) => head.parentElement.dataset.step);
  });
}

/**
 * For every timing track, in row order: its left edge and width, and where its bar starts and ends
 * as a fraction of the track (0 = scenario start, 1 = scenario end; null without a bar).
 */
function timingBarPositions(page) {
  return page.locator('.gantt-track').evaluateAll((tracks) =>
    tracks.map((track) => {
      const axis = track.getBoundingClientRect();
      const bar = track.querySelector('.gantt-bar')?.getBoundingClientRect();
      return {
        left: axis.left,
        width: axis.width,
        start: bar ? (bar.left - axis.left) / axis.width : null,
        end: bar ? (bar.right - axis.left) / axis.width : null,
      };
    }),
  );
}

/**
 * Whether the drawn lifeline of resource `resourceId` (in `root`) passes through `heading`: tested
 * at 10%, 50% and 90% of the heading's height, on the centre of the resource's column.
 */
async function lifelineCrossesHeading(root, heading, resourceId) {
  const bounds = await heading.boundingBox();
  if (!bounds) throw new Error('The heading is not rendered.');
  return root.evaluate(
    (node, { bounds, resourceId }) => {
      const inColumn = (element) => element.dataset.resourceColumn === resourceId;
      const lifeline = [...node.querySelectorAll('.matrix-track-bridges path')].find(inColumn);
      const column = [...node.querySelectorAll('.matrix-cell')]
        .filter(inColumn)
        .map((cell) => cell.getBoundingClientRect())
        .find((cell) => cell.width > 0);
      if (!lifeline || !column) return false;
      const toSvg = lifeline.getScreenCTM().inverse();
      const x = (column.left + column.right) / 2;
      return [0.1, 0.5, 0.9].every((fraction) =>
        lifeline.isPointInStroke(new DOMPoint(x, bounds.y + bounds.height * fraction).matrixTransform(toSvg)),
      );
    },
    { bounds, resourceId },
  );
}

/**
 * Whether every row of the open resource-lanes popover sits exactly beside its step row in the card
 * (same top and height within 1px; both zero-height when the step row is hidden).
 */
function lanesRowsMatchTheCard(page) {
  return page.evaluate(() => {
    const dialog = document.querySelector('.matrix-lanes-popover');
    const cardRows = [
      ...dialog
        .closest('.card')
        .querySelectorAll('.scenario-drill:not(.matrix-lanes-popover .scenario-drill) .step-entry'),
    ];
    return [...dialog.querySelectorAll('.matrix-row')].every((laneRow) => {
      const source = cardRows.find((row) => row.dataset.step === laneRow.dataset.step);
      if (!source) return false;
      const a = source.getBoundingClientRect();
      const b = laneRow.getBoundingClientRect();
      return a.height === 0 ? b.height === 0 : Math.abs(a.top - b.top) < 1 && Math.abs(a.height - b.height) < 1;
    });
  });
}

/**
 * The geometry of a join guide (the vertical line from a step's prerequisites to the step):
 *   x, top, bottom   the line's left edge and vertical extent
 *   start            where the joining step's bar starts
 *   first            top of the highest source row among `sourceIds`
 *   last, right      bottom and right edge of the joining step's timing track
 *   dashed           the line's stroke-dasharray
 *   ticks            how many markers the guide draws
 */
function joinGuideGeometry(join, sourceIds) {
  return join.evaluate((node, ids) => {
    const trackOf = (id) =>
      document.querySelector(`.step-entry[data-step="${id}"] .gantt-track`).getBoundingClientRect();
    const line = node.querySelector('.gantt-join-line');
    const bounds = line.getBoundingClientRect();
    const joining = document.querySelector(`.step-entry[data-step="${node.dataset.joinStep}"]`);
    const track = joining.querySelector('.gantt-track').getBoundingClientRect();
    const bar = joining.querySelector('.gantt-bar').getBoundingClientRect();
    return {
      x: bounds.left,
      start: bar.left,
      top: bounds.top,
      bottom: bounds.bottom,
      first: Math.min(...ids.map((id) => trackOf(id).top)),
      last: track.bottom,
      right: track.right,
      dashed: getComputedStyle(line).strokeDasharray,
      ticks: node.querySelectorAll('.gantt-join-marker').length,
    };
  }, sourceIds);
}

/** The markers of a join guide, in order: the step each marks and its kind (finished, last, join). */
function joinMarkers(join) {
  return join
    .locator('.gantt-join-marker')
    .evaluateAll((markers) =>
      markers.map((marker) => ({ step: marker.dataset.sourceStep, kind: marker.dataset.kind })),
    );
}

/** The vertical segments of a join guide, in order: the row each crosses and whether it is solid. */
function joinSegments(join) {
  return join.locator('.gantt-join-segment').evaluateAll((segments) =>
    segments.map((segment) => ({
      step: segment.dataset.sourceStep,
      solid: getComputedStyle(segment).strokeDasharray === 'none',
    })),
  );
}

/** Each marker's kind and its left and right edges relative to the guide line (negative = before it). */
function markerOffsetsFromLine(join) {
  return join.evaluate((node) => {
    const x = node.querySelector('.gantt-join-line').getBoundingClientRect().left;
    return [...node.querySelectorAll('.gantt-join-marker')].map((marker) => {
      const box = marker.getBoundingClientRect();
      return { kind: marker.dataset.kind, left: box.left - x, right: box.right - x };
    });
  });
}

/** Whether any segment of the join guide is drawn across the timing track of step `stepId`. */
function joinCrossesRow(join, stepId) {
  return join.evaluate((node, id) => {
    const line = node.querySelector('.gantt-join-line');
    const row = document.querySelector(`.step-entry[data-step="${id}"] .gantt-track`).getBoundingClientRect();
    const x = line.getBoundingClientRect().left;
    const toSvg = line.getScreenCTM().inverse();
    const segments = [...line.querySelectorAll('path')];
    for (let y = row.top + 1; y < row.bottom - 1; y += 0.5) {
      const point = new DOMPoint(x, y).matrixTransform(toSvg);
      if (segments.some((segment) => segment.isPointInStroke(point))) return true;
    }
    return false;
  }, stepId);
}

/**
 * The join of a step that queued after its prerequisites finished:
 *   release     x of `releaseFraction` along the queued step's track (when its last prerequisite ended)
 *   start       x where the queued step's bar starts
 *   segments    the join's vertical segments: row, x, solid
 *   marker      left edge of the joining arrow
 *   hatch       the wait hatching's box (null when there is none or it is hidden)
 *   row         top and bottom of the queued step's track
 *   background  the hatching's background-image
 */
function queuedJoinGeometry(page, { queuedStep, releaseFraction }) {
  return page.evaluate(
    ({ id, fraction }) => {
      const entry = document.querySelector(`.step-entry[data-step="${id}"]`);
      const track = entry.querySelector('.gantt-track').getBoundingClientRect();
      const wait = entry.querySelector('.gantt-wait');
      const join = document.querySelector(`.gantt-join[data-join-step="${id}"]`);
      const segments = [...join.querySelectorAll('.gantt-join-segment')].map((segment) => ({
        step: segment.dataset.sourceStep,
        x: segment.getBoundingClientRect().left,
        solid: getComputedStyle(segment).strokeDasharray === 'none',
      }));
      const hatch = wait && !wait.hidden ? wait.getBoundingClientRect() : null;
      return {
        release: track.left + track.width * fraction,
        start: entry.querySelector('.gantt-bar').getBoundingClientRect().left,
        segments,
        marker: join.querySelector('.gantt-join-marker[data-kind="join"]').getBoundingClientRect().left,
        hatch: hatch && { left: hatch.left, right: hatch.right, top: hatch.top, bottom: hatch.bottom },
        row: { top: track.top, bottom: track.bottom },
        background: wait && getComputedStyle(wait).backgroundImage,
      };
    },
    { id: queuedStep, fraction: releaseFraction },
  );
}

module.exports = {
  INDENT_PER_DEPTH,
  stepIndentation,
  branchHeadingIndentation,
  rowsWhereTimingMissesTheBackground,
  rowsWhereTimingRunsIntoTheMatrix,
  timingBarPositions,
  lifelineCrossesHeading,
  lanesRowsMatchTheCard,
  joinGuideGeometry,
  joinMarkers,
  joinSegments,
  markerOffsetsFromLine,
  joinCrossesRow,
  queuedJoinGeometry,
};
