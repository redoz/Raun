// Measurements of the rendered resource matrix that need more than one element's box.
//
// Every function runs in the page and returns plain numbers or strings; the specs compare them.
// Boxes are border boxes from getBoundingClientRect, in CSS pixels relative to the viewport.

// --- Rows and headings -------------------------------------------------------------------------

/**
 * For every visible card head and step head: the distance from the timing's right edge to the
 * right border that encloses it. A step head outside the matrix sits in a step row that owns the
 * border; a head inside the matrix (and a card head) owns it itself.
 */
function timingInsets(page) {
  return page.locator('.card-head,.step-head').evaluateAll((heads) =>
    heads
      .filter((head) => head.getBoundingClientRect().height > 0)
      .map((head) => {
        const time = head.querySelector('.dur,.dm');
        const boundary =
          head.matches('.step-head') && !head.closest('.resource-matrix') ? head.closest('.step-entry') : head;
        return boundary.getBoundingClientRect().right - time.getBoundingClientRect().right;
      }),
  );
}

/**
 * For every visible step head: the gap between the status square and the title, less the part
 * of the dependency gutter beyond its 8px default (shifted by the dependency offset). What remains
 * is the title's own inset, which must not hide an empty number column.
 */
function titleInsetsAfterStatus(page) {
  return page.locator('.step-head').evaluateAll((heads) =>
    heads
      .filter((head) => head.getBoundingClientRect().height > 0)
      .map((head) => {
        const title = head.querySelector('.dn').getBoundingClientRect();
        const status = head.querySelector('.scenario-status').getBoundingClientRect();
        const style = getComputedStyle(head);
        const gutter = parseFloat(style.getPropertyValue('--dependency-gutter')) || 8;
        const offset = parseFloat(style.getPropertyValue('--dependency-offset')) || 0;
        return title.left - status.right - (gutter - 8 - offset);
      }),
  );
}

/** The vertical gap between each open card and the open card right above it, once animations end. */
function gapsBetweenAdjacentOpenCards(page) {
  return page.locator('.card:not(.collapsed)+.card:not(.collapsed)').evaluateAll(async (cards) => {
    const pairs = cards.flatMap((card) => [card, card.previousElementSibling]);
    await Promise.all(pairs.map((card) => card.scenarioAnimation?.finished.catch(() => {})));
    return cards.map(
      (card) => card.getBoundingClientRect().top - card.previousElementSibling.getBoundingClientRect().bottom,
    );
  });
}

/** For every matrix step note: its left edge relative to the step title, and its gap below the title. */
function noteOffsetsFromTitles(page) {
  return page.locator('.matrix-row>.step-notes').evaluateAll((nodes) =>
    nodes.map((node) => {
      const note = node.querySelector('.step-note').getBoundingClientRect();
      const title = node.parentElement.querySelector('.step-head .dn').getBoundingClientRect();
      return { left: note.left - title.left, gap: note.top - title.bottom };
    }),
  );
}

/**
 * For every visible step row with notes: the timing background (gantt track), the notes, and the
 * left edge of the row's first visible matrix cell (none when the row has no visible cell).
 */
function timingBackgroundsBesideNotes(page) {
  return page.locator('.step-entry:has(>.step-notes)').evaluateAll((rows) =>
    rows
      .filter((row) => row.getBoundingClientRect().height > 0)
      .map((row) => {
        const track = row.querySelector('.gantt-track').getBoundingClientRect();
        const notes = row.querySelector('.step-notes').getBoundingClientRect();
        const cell = Array.from(row.querySelectorAll('.matrix-cell,.matrix-summary-cell'))
          .map((candidate) => candidate.getBoundingClientRect())
          .find((rect) => rect.width > 0);
        return {
          step: row.dataset.step,
          track: { top: track.top, bottom: track.bottom, right: track.right },
          notes: { top: notes.top, bottom: notes.bottom },
          cellLeft: cell?.left,
        };
      }),
  );
}

/** The top border colours of the lane headings `headers` matches, in order. */
function laneColors(headers) {
  return headers.evaluateAll((nodes) => nodes.map((node) => getComputedStyle(node).borderTopColor));
}

/**
 * Lane lines that do not stop at their events, as readable problems (none when all is well).
 * A lane with one event must not draw a line; a lane with more must draw one, and its line (the
 * ::before of the track cells) must start no higher than the first event and end no lower than
 * the last, with 1px of tolerance.
 */
function laneLineProblems(page) {
  return page.evaluate(() => {
    const problems = [];
    const lineEnds = (first, last) => ({
      top: first.getBoundingClientRect().top + parseFloat(getComputedStyle(first, '::before').top),
      bottom: last.getBoundingClientRect().bottom - parseFloat(getComputedStyle(last, '::before').bottom),
    });
    const checkLane = (cells) => {
      const events = cells.filter((cell) => cell.querySelector('.matrix-event'));
      const tracks = cells.filter((cell) => cell.classList.contains('matrix-track'));
      if (events.length === 0) return;
      if (events.length === 1) {
        if (tracks.length) problems.push('Single event extends a line');
        return;
      }
      if (!tracks.length) return void problems.push('Multiple events have no connecting line');
      const firstEvent = events[0].querySelector('.matrix-event').getBoundingClientRect();
      const lastEvent = events.at(-1).querySelector('.matrix-event:last-child').getBoundingClientRect();
      const line = lineEnds(events[0], events.at(-1));
      if (line.top < firstEvent.top - 1) problems.push('Line extends above first event');
      if (line.bottom > lastEvent.bottom + 1) problems.push('Line extends below last event');
    };
    for (const matrix of document.querySelectorAll('.resource-matrix')) {
      for (const header of matrix.closest('.card').querySelectorAll('.matrix-resource')) {
        const column = header.dataset.resourceColumn;
        checkLane(
          Array.from(matrix.querySelectorAll('.matrix-cell')).filter((cell) => cell.dataset.resourceColumn === column),
        );
      }
    }
    return problems;
  });
}

/** The boxes of the card's heading row, head, lane headings and their captions, and matrix rows. */
function cardGridGeometry(card) {
  return card
    .locator('.scenario-heading-row,.card-head,.matrix-resource,.matrix-resource small,.matrix-row')
    .evaluateAll((nodes) =>
      nodes.map((node) => {
        const { x, y, width, height } = node.getBoundingClientRect();
        return { x, y, width, height };
      }),
    );
}

// --- Title references ---------------------------------------------------------------------------

/**
 * How each resource mention in a step title is drawn: its text colour against the title's, its
 * underline (colour, line, style, offset, thickness), its border, and the phase word's colour and
 * decoration. Colours are also compared as distances (sum of RGB differences) from the muted
 * duration text: the underline's tint distance against the lane colour's own distance.
 */
function mentionStyles(mentions) {
  return mentions.evaluateAll((links) => {
    const rgb = (color) =>
      color
        .match(/[0-9.]+/g)
        .slice(0, 3)
        .map(Number)
        .map((value) => (color.startsWith('color(srgb') ? value * 255 : value));
    const distance = (a, b) => rgb(a).reduce((sum, value, index) => sum + Math.abs(value - rgb(b)[index]), 0);
    return links.map((link) => {
      const card = link.closest('.card');
      const column = Array.from(card.querySelectorAll('.matrix-resource')).find(
        (header) => header.dataset.resourceColumn === link.dataset.messageResource,
      );
      const style = getComputedStyle(link);
      const muted = getComputedStyle(card.querySelector('.card-head .dur')).color;
      const phase = getComputedStyle(link.closest('.dn').querySelector('.phase-given,.phase-when,.phase-then'));
      return {
        text: style.color,
        normal: getComputedStyle(link.closest('.dn')).color,
        underline: style.textDecorationColor,
        tintDistance: distance(style.textDecorationColor, muted),
        resourceDistance: distance(getComputedStyle(column).borderTopColor, muted),
        line: style.textDecorationLine,
        pattern: style.textDecorationStyle,
        offset: style.textUnderlineOffset,
        thickness: style.textDecorationThickness,
        border: style.borderBottomWidth,
        phaseText: phase.color,
        phaseLine: phase.textDecorationLine,
      };
    });
  });
}

/** How each resource reference in a log line is drawn, next to the same resource's title mention. */
function logReferenceStyles(card) {
  return card.locator('.logs .message-resource').evaluateAll((links) =>
    links.map((link) => {
      const title = Array.from(link.closest('.card').querySelectorAll('.dn .message-resource')).find(
        (mention) => mention.dataset.messageResource === link.dataset.messageResource,
      );
      const style = getComputedStyle(link);
      return {
        color: link.style.getPropertyValue('--resource-color'),
        titleColor: title.style.getPropertyValue('--resource-color'),
        underline: style.textDecorationColor,
        titleUnderline: getComputedStyle(title).textDecorationColor,
        line: style.textDecorationLine,
        pattern: style.textDecorationStyle,
      };
    }),
  );
}

// --- Scenario disclosure ------------------------------------------------------------------------

/**
 * Opens the collapsed card and closes it again by clicking its head, noting whether each click
 * started an animation and the height of the revealed body once each one finished.
 */
function scenarioOpenCloseRoundTrip(card) {
  return card.evaluate(async (element) => {
    const head = element.querySelector('.card-head');
    const revealHeight = () => element.querySelector('.scenario-reveal').getBoundingClientRect().height;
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
function scenarioOpenCloseImmediately(card) {
  return card.evaluate((element) => {
    const head = element.querySelector('.card-head');
    const revealHeight = () => element.querySelector('.scenario-reveal').getBoundingClientRect().height;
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
function stateAfterRapidToggles(card) {
  return card.evaluate(async (element) => {
    const head = element.querySelector('.card-head');
    const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
    head.click();
    await pause(30);
    head.click();
    await pause(20);
    head.click();
    if (element.scenarioAnimation) await element.scenarioAnimation.finished;
    const settled = {
      collapsed: element.classList.contains('collapsed'),
      animating: element.classList.contains('is-animating'),
      revealHeight: element.querySelector('.scenario-reveal').getBoundingClientRect().height,
    };
    head.click();
    if (element.scenarioAnimation) await element.scenarioAnimation.finished;
    return settled;
  });
}

/**
 * Margins and body height of a collapsed card while it opens and closes, by pausing its
 * animations: at the start of opening, 80ms into it, at the start of the reversal that a second
 * click makes, and after the reversal finished; plus whether any animation state was left behind.
 */
function marginsThroughDisclosure(card) {
  return card.evaluate(async (element) => {
    const head = element.querySelector('.card-head');
    const measure = () => {
      const style = getComputedStyle(element);
      return {
        top: parseFloat(style.marginTop),
        bottom: parseFloat(style.marginBottom),
        body: element.querySelector('.scenario-reveal').getBoundingClientRect().height,
      };
    };
    head.click();
    const opening = element.scenarioAnimation;
    opening.pause();
    opening.currentTime = 0;
    const start = measure();
    opening.currentTime = 80;
    const middle = measure();
    head.click();
    const closing = element.scenarioAnimation;
    closing.pause();
    closing.currentTime = 0;
    const reversed = measure();
    closing.play();
    await closing.finished;
    const stale = element.classList.contains('is-animating') || Boolean(element.scenarioAnimation);
    return { start, middle, reversed, end: measure(), stale };
  });
}

/** The two cards of `group` that neighbour each other first, and their spacing. */
class NeighborCards {
  constructor(group) {
    this.cards = group.locator('.card');
    this.upper = this.cards.nth(0);
    this.lower = this.cards.nth(1);
  }

  /** Opens or closes the first two cards (true = open) and waits for every animation in the group. */
  async setOpen(upperOpen, lowerOpen) {
    await this.cards.evaluateAll(
      (cards, states) => {
        states.forEach((open, index) => {
          if (cards[index].classList.contains('collapsed') === open) cards[index].querySelector('.card-head').click();
        });
      },
      [upperOpen, lowerOpen],
    );
    await this.cards.evaluateAll((cards) =>
      Promise.all(
        cards
          .flatMap((card) => card.getAnimations({ subtree: true }))
          .map((animation) => animation.finished.catch(() => {})),
      ),
    );
  }

  /** Box, margins, padding and head position of both cards, relative to the top of their group. */
  geometry() {
    return this.cards.evaluateAll((cards) =>
      cards.slice(0, 2).map((card) => {
        const rect = card.getBoundingClientRect();
        const head = card.querySelector('.card-head').getBoundingClientRect();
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
  edgeMargins() {
    return this.cards.evaluateAll((cards) =>
      [cards[0], cards.at(-1)].map((card) => {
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

// --- Step evidence ------------------------------------------------------------------------------

/** Waits for the step row's expand/collapse animation, if one is running. */
function stepAnimationSettled(row) {
  return row.evaluate(async (element) => {
    await element.stepAnimation?.finished;
  });
}

/** Horizontal distance between the step row's log text and its status square. */
function logOffsetFromStatus(row) {
  return row.evaluate(
    (element) =>
      element.querySelector('.logs').getBoundingClientRect().left -
      element.querySelector('.step-head>.scenario-status').getBoundingClientRect().left,
  );
}

/**
 * The lane continuations beside an open step's body: how many there are, how many lanes the card
 * has, and for each whether it spans the whole body with a solid left border.
 */
function continuationsBesideBody(row) {
  return row.evaluate((element) => {
    const body = element.querySelector('.step-body').getBoundingClientRect();
    const columns = Array.from(element.querySelectorAll('.matrix-continuation'));
    return {
      lanes: element.closest('.card').querySelectorAll('.matrix-resource').length,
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
function stepAfterReversedClose(row) {
  return row.evaluate(async (element) => {
    await element.stepAnimation?.finished;
    const control = element.querySelector('.step-logs-toggle');
    control.click();
    const closing = element.stepAnimation;
    closing.pause();
    closing.currentTime = 80;
    const middleHeight = element.querySelector('.step-body').getBoundingClientRect().height;
    control.click();
    await element.stepAnimation?.finished;
    return { open: element.classList.contains('open'), inert: element.querySelector('.step-body').inert, middleHeight };
  });
}

/** Whether the step row has an animation object, and whether its body is inert. */
function stepMotionState(row) {
  return row.evaluate((element) => ({
    animating: Boolean(element.stepAnimation),
    inert: element.querySelector('.step-body').inert,
  }));
}

// --- Connections and lanes ----------------------------------------------------------------------

/** The y at which each connection path in `row` starts, from its "M x y" command. */
const PATH_START = /^M ([^ ]+) ([^ ]+)/;
/** A straight connection: move, then one horizontal line. */
const STRAIGHT_PATH = /^M [^ ]+ [^ ]+ H [^ ]+$/;

/** A connection's height against its row's, and its path. */
function connectionShape(connection) {
  return connection.evaluate((svg) => ({
    height: svg.getBoundingClientRect().height,
    rowHeight: svg.closest('.matrix-row').clientHeight,
    path: svg.querySelector('path').getAttribute('d'),
  }));
}

/**
 * Where a row's connections run: the mean start height of all of them, against the centre of the
 * row's first matrix cell (both relative to the row's top); plus this connection's and the row's
 * heights.
 */
function connectionLanesAgainstSource(connection) {
  return connection.evaluate((svg, pattern) => {
    const row = svg.closest('.matrix-row');
    const bounds = row.getBoundingClientRect();
    const source = row.querySelector('.matrix-cell').getBoundingClientRect();
    const starts = Array.from(row.querySelectorAll('.matrix-connection'), (each) =>
      Number(each.querySelector('path').getAttribute('d').match(new RegExp(pattern))[2]),
    );
    return {
      height: svg.getBoundingClientRect().height,
      rowHeight: row.clientHeight,
      laneCenter: starts.reduce((sum, y) => sum + y, 0) / starts.length,
      sourceCenter: (source.top + source.bottom) / 2 - bounds.top,
    };
  }, PATH_START.source);
}

/**
 * The connections of the first row that has any (arrows excluded): their start heights, sorted,
 * the centre of the row's first matrix cell relative to the row, and their paths.
 */
function connectionBundle(page) {
  return page
    .locator('.matrix-row')
    .filter({ has: page.locator('.matrix-connection') })
    .first()
    .evaluate((row, pattern) => {
      const paths = Array.from(row.querySelectorAll('.matrix-connection path:not(.matrix-arrow)'));
      const bounds = row.getBoundingClientRect();
      const cell = row.querySelector('.matrix-cell').getBoundingClientRect();
      return {
        starts: paths.map((path) => Number(path.getAttribute('d').match(new RegExp(pattern))[2])).sort((a, b) => a - b),
        cellCenter: (cell.top + cell.bottom) / 2 - bounds.top,
        paths: paths.map((path) => path.getAttribute('d')),
      };
    }, PATH_START.source);
}

/** The lane line's (::before) left offset in a continuation cell, and half the cell's width. */
function lifelinePosition(cell) {
  return cell.evaluate((element) => ({
    lineLeft: parseFloat(getComputedStyle(element, '::before').left),
    halfWidth: element.clientWidth / 2,
  }));
}

/** The aria-labels of every connection on the page. */
const connectionLabels = (page) =>
  page.locator('.matrix-connection').evaluateAll((nodes) => nodes.map((node) => node.getAttribute('aria-label')));

// --- Hit testing and the inspector --------------------------------------------------------------

/**
 * Whether the element is what a click at its centre would hit even with a transparent full-page
 * cover at the highest z-index: true only for an element in the browser's top layer.
 */
function isAboveEverything(locator) {
  return locator.evaluate((element) => {
    const cover = document.createElement('div');
    cover.style.cssText = 'position:fixed;inset:0;z-index:2147483647;background:transparent';
    document.body.appendChild(cover);
    try {
      const rect = element.getBoundingClientRect();
      return element.contains(document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2));
    } finally {
      cover.remove();
    }
  });
}

/** Whether a click at the element's centre would hit it (it is not covered or clipped). */
function isHitAtCenter(locator) {
  return locator.evaluate((element) => {
    const rect = element.getBoundingClientRect();
    return element.contains(document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2));
  });
}

/** The captured snapshot (data-resource-data) of the focused element. */
const focusedSnapshot = (page) => page.evaluate(() => document.activeElement?.getAttribute('data-resource-data'));

/** Replaces navigator.clipboard with one that records what the report copies. */
const recordClipboard = (page) =>
  page.evaluate(() => {
    window.resourceCopies = [];
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: async (text) => window.resourceCopies.push(text) },
    });
  });

/** The text the report copied last (after recordClipboard). */
const lastCopied = (page) => page.evaluate(() => window.resourceCopies.at(-1));

/** The card's width and height. */
const cardSize = (card) =>
  card.evaluate((element) => {
    const { width, height } = element.getBoundingClientRect();
    return { width, height };
  });

// --- The lanes popover --------------------------------------------------------------------------

/**
 * How the lanes popover lies over its scenario card, once every step animation has finished: its
 * top and height against the card's, each of its step rows against the card's own row at the same
 * index, and how far its lane scroller overflows vertically.
 */
function lanesOverlayAlignment(lanes) {
  return lanes.evaluate(async (popup) => {
    const card = popup.closest('.card');
    const rows = Array.from(card.querySelectorAll('.scenario-scroll .step-entry'));
    await Promise.all(rows.map((row) => row.stepAnimation?.finished));
    await new Promise(requestAnimationFrame);
    const cardBox = card.getBoundingClientRect();
    const popupBox = popup.getBoundingClientRect();
    const original = Array.from(card.querySelector('.scenario-sheet').querySelectorAll('.step-entry'));
    const scroller = popup.querySelector('.matrix-scroll');
    return {
      top: popupBox.top - cardBox.top,
      height: popupBox.height - cardBox.height,
      rows: Array.from(popup.querySelectorAll('.step-entry')).map((row, index) => {
        const overlay = row.getBoundingClientRect();
        const source = original[index].getBoundingClientRect();
        return { top: overlay.top - source.top, height: overlay.height - source.height };
      }),
      verticalOverflow: scroller.scrollHeight - scroller.clientHeight,
    };
  });
}

/** How far the lanes popover's top and height are from its card's, as absolute distances. */
function lanesDistanceFromCard(page) {
  return page.evaluate(() => {
    const popup = document.querySelector('.matrix-lanes-popover');
    const popupBox = popup.getBoundingClientRect();
    const cardBox = popup.closest('.card').getBoundingClientRect();
    return { top: Math.abs(popupBox.top - cardBox.top), height: Math.abs(popupBox.height - cardBox.height) };
  });
}

/** Whether a click 10px inside the popover's right edge, at the app bar's middle height, hits the app bar. */
function appBarHitBesideLanes(lanes) {
  return lanes.evaluate((popup) => {
    const bar = document.querySelector('.appbar');
    const barBox = bar.getBoundingClientRect();
    return bar.contains(
      document.elementFromPoint(popup.getBoundingClientRect().right - 10, barBox.top + barBox.height / 2),
    );
  });
}

/** Starts recording every scrollLeft the scroller passes through. */
function recordScrollPositions(scroller) {
  return scroller.evaluate((node) => {
    node.scrollPositions = [];
    node.addEventListener('scroll', () => node.scrollPositions.push(node.scrollLeft));
  });
}

/** The scroll positions recorded since recordScrollPositions. */
const recordedScrollPositions = (scroller) => scroller.evaluate((node) => node.scrollPositions);

/** The scroller's scrollLeft once it has stayed put for four animation frames. */
function settledScrollLeft(scroller) {
  return scroller.evaluate(async (node) => {
    let previous = node.scrollLeft;
    let stableFrames = 0;
    while (stableFrames < 4) {
      await new Promise(requestAnimationFrame);
      stableFrames = node.scrollLeft === previous ? stableFrames + 1 : 0;
      previous = node.scrollLeft;
    }
    return node.scrollLeft;
  });
}

/** Clicks the button twice within one task, as fast as a person never could. */
const clickTwiceAtOnce = (button) =>
  button.evaluate((element) => {
    element.click();
    element.click();
  });

/** Waits two animation frames, long enough for a resize to be laid out and observed. */
const nextFrames = (page) =>
  page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))));

// --- Source identifiers -------------------------------------------------------------------------

/** The current opacity of the code identifier (.report-meta) inside `owner`. */
const identifierOpacity = (owner) => owner.locator('.report-meta').evaluate((node) => getComputedStyle(node).opacity);

/** The identifier's opacity once its running animations (a fade in or out) have finished. */
const settledIdentifierOpacity = (owner) =>
  owner.locator('.report-meta').evaluate(async (node) => {
    await Promise.all(node.getAnimations({ subtree: true }).map((animation) => animation.finished.catch(() => {})));
    return getComputedStyle(node).opacity;
  });

/** Opacity, font style, size and family of every code identifier, and the lane caption's font family. */
function identifierStyles(page) {
  return page.locator('.report-meta').evaluateAll((nodes) => {
    const captionFont = getComputedStyle(document.querySelector('.matrix-resource small')).fontFamily;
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
const translation = (locator) =>
  locator.evaluate((node) => {
    const matrix = new DOMMatrix(getComputedStyle(node).transform);
    return { x: matrix.m41, y: matrix.m42 };
  });

/**
 * Where a revealed identifier sits beside the label `labelSelector` inside `owner`: the gap from the
 * label's end to the identifier's text (after its left padding), the vertical offset between the
 * centres of their boxes and of their text, and the height of the identifier's link.
 */
function identifierPlacement(owner, labelSelector) {
  return owner.evaluate((node, selector) => {
    const textBox = (element) => {
      const range = document.createRange();
      range.selectNodeContents(element);
      return range.getBoundingClientRect();
    };
    const meta = node.querySelector('.report-meta');
    const label = node.querySelector(selector).getBoundingClientRect();
    const metaBox = meta.getBoundingClientRect();
    const labelText = textBox(node.querySelector(selector));
    const codeText = textBox(node.querySelector('.report-meta [dir=ltr]'));
    return {
      gap: metaBox.left + parseFloat(getComputedStyle(meta).paddingLeft) - label.right,
      centerOffset: (metaBox.top + metaBox.bottom - label.top - label.bottom) / 2,
      textCenterOffset: (codeText.top + codeText.bottom - labelText.top - labelText.bottom) / 2,
      linkHeight: node.querySelector('.report-meta>.leading-ellipsis').getBoundingClientRect().height,
    };
  }, labelSelector);
}

module.exports = {
  identifierOpacity,
  settledIdentifierOpacity,
  identifierStyles,
  translation,
  identifierPlacement,
  lanesOverlayAlignment,
  lanesDistanceFromCard,
  appBarHitBesideLanes,
  recordScrollPositions,
  recordedScrollPositions,
  settledScrollLeft,
  clickTwiceAtOnce,
  nextFrames,
  timingInsets,
  titleInsetsAfterStatus,
  gapsBetweenAdjacentOpenCards,
  noteOffsetsFromTitles,
  timingBackgroundsBesideNotes,
  laneColors,
  laneLineProblems,
  cardGridGeometry,
  mentionStyles,
  logReferenceStyles,
  scenarioOpenCloseRoundTrip,
  scenarioOpenCloseImmediately,
  stateAfterRapidToggles,
  marginsThroughDisclosure,
  NeighborCards,
  stepAnimationSettled,
  logOffsetFromStatus,
  continuationsBesideBody,
  stepAfterReversedClose,
  stepMotionState,
  STRAIGHT_PATH,
  connectionShape,
  connectionLanesAgainstSource,
  connectionBundle,
  lifelinePosition,
  connectionLabels,
  isAboveEverything,
  isHitAtCenter,
  focusedSnapshot,
  recordClipboard,
  lastCopied,
  cardSize,
};
