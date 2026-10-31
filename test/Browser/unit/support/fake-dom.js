// A small, deterministic stand-in for the browser DOM, for unit tests of the report's JavaScript.
//
// The unit tests run slices of the real report template in `node:vm` (see report-template.js).
// That code builds elements, reads and writes attributes, sets innerHTML, adds listeners and
// queries the tree. This file models exactly those parts of the DOM and nothing else: there is no
// layout, no CSS, no rendering and no timing. Everything is synchronous and in memory, so a test
// that passes once passes every time.
//
// What a test can rely on, and where the fake deliberately differs from a browser, is written on
// each class below. When the report starts using a DOM feature that is not here, add it here, with
// a comment, rather than in a test file.

/** Turns the five entities that the report's `esc` produces back into characters. */
function decodeEntities(text) {
  return text
    .replaceAll('&quot;', '"')
    .replaceAll('&#39;', "'")
    .replaceAll('&lt;', '<')
    .replaceAll('&gt;', '>')
    .replaceAll('&amp;', '&');
}

/** `data-step-id` -> `stepId`, the way the browser names dataset keys. */
function datasetKey(attributeName) {
  return attributeName.slice('data-'.length).replace(/-([a-z])/g, (_, letter) => letter.toUpperCase());
}

/**
 * An element's inline style.
 *
 * Models: `setProperty`, `getPropertyValue` and `removeProperty` for any property name (custom
 * properties such as `--coverage-list-size` included), and plain assignment such as `style.width`.
 * Does not model: CSS parsing, shorthands, or any link between `setProperty('width')` and
 * `style.width`. A value that was never set reads as ''.
 */
class FakeStyle {
  #properties = new Map();

  setProperty(name, value) {
    this.#properties.set(name, String(value));
  }

  getPropertyValue(name) {
    return this.#properties.get(name) ?? '';
  }

  removeProperty(name) {
    this.#properties.delete(name);
  }
}

/**
 * The class list of one element, read from and written to its `class` attribute.
 *
 * Models: `contains`, `add`, `remove` and `toggle(name, force)`. The attribute is kept as single
 * spaces between names with no leading or trailing space, so tests may compare `className` exactly.
 */
class FakeClassList {
  #element;

  constructor(element) {
    this.#element = element;
  }

  #names() {
    return this.#element.className.split(' ').filter(Boolean);
  }

  contains(name) {
    return this.#names().includes(name);
  }

  add(name) {
    if (!this.contains(name)) this.#element.className = [...this.#names(), name].join(' ');
  }

  remove(name) {
    this.#element.className = this.#names()
      .filter((existing) => existing !== name)
      .join(' ');
  }

  /** Adds or removes `name` and returns whether it is now present; `force` decides when given. */
  toggle(name, force) {
    const present = force ?? !this.contains(name);
    if (present) this.add(name);
    else this.remove(name);
    return present;
  }
}

/**
 * One event on its way through the fake tree.
 *
 * Models: `type`, `target`, `preventDefault()` (sets `defaultPrevented`) and `stopPropagation()`.
 * Any extra fields a test passes (such as `key` or `relatedTarget`) are copied onto the event.
 * `stopPropagation()` lets the remaining listeners on the current node run, then stops bubbling
 * (including on to the document). Does not model: capture phase, `currentTarget`,
 * `stopImmediatePropagation`, default actions. In particular a keydown on a
 * button does NOT synthesise a click: tests that mean "the user pressed Enter on a native button"
 * dispatch the click themselves, as the browser would.
 */
class FakeEvent {
  constructor(type, target, init = {}) {
    this.type = type;
    this.target = target;
    this.defaultPrevented = false;
    this.propagationStopped = false;
    Object.assign(this, init);
  }

  preventDefault() {
    this.defaultPrevented = true;
  }

  stopPropagation() {
    this.propagationStopped = true;
  }
}

// One compound selector the fake understands: `:scope`, or an optional tag (or `*`) followed by any
// number of `.class`, `[attribute]`, `[attribute="value"]` and `[attribute=value]`, then optionally
// `:popover-open`. Sticky, so the tokenizer reads it at an exact position.
const COMPOUND_SELECTOR =
  /(?<scope>:scope)|(?<tag>[a-z][\w-]*|\*)?(?<rest>(?:\.[\w-]+|\[[\w-]+(?:="[^"]*"|=[^\]"\s]+)?\])*)(?<popoverOpen>:popover-open)?/iy;

// A combinator between two compounds: `>` (child, any spacing) or plain whitespace (descendant).
const COMBINATOR = /\s*>\s*|\s+/y;

/** Thrown for selector syntax the fake does not model, so a test never matches by accident. */
function unsupportedSelector(selector, why) {
  return new Error(`fake-dom does not model the selector ${JSON.stringify(selector)}: ${why}.`);
}

/** Reads the sticky `pattern` at `position` in `text`, or returns null. */
function readAt(pattern, text, position) {
  pattern.lastIndex = position;
  const match = pattern.exec(text);
  return match && match[0] !== '' ? match : null;
}

/**
 * Parses one complex selector: compounds (see COMPOUND_SELECTOR) joined by child (`>`) or
 * descendant (whitespace) combinators. Returns the compounds leftmost first, each with the
 * combinator that joins it to the compound on its left (`combinator` is undefined on the first).
 * Throws for everything else, among it `~` and `+`, `#id`, and every pseudo-class except
 * `:popover-open` and a leading `:scope`, which is allowed only when `allowScope` is true (inside
 * querySelector(All), where it stands for the element being queried).
 */
function parseComplexSelector(selector, allowScope) {
  const compounds = [];
  let position = 0;
  let combinator;
  for (;;) {
    const compound = readAt(COMPOUND_SELECTOR, selector, position);
    if (!compound) {
      const rest = JSON.stringify(selector.slice(position));
      throw unsupportedSelector(selector, `expected a tag, .class, [attribute] or :popover-open compound at ${rest}`);
    }
    if (compound.groups.scope && (compounds.length > 0 || !allowScope)) {
      throw unsupportedSelector(selector, ':scope is only modelled first, in querySelector(All)');
    }
    compounds.push({ combinator, ...compound.groups });
    position += compound[0].length;
    if (position === selector.length) return compounds;
    const next = readAt(COMBINATOR, selector, position);
    if (!next || position + next[0].length === selector.length) {
      throw unsupportedSelector(selector, `expected " > " or a space at ${JSON.stringify(selector.slice(position))}`);
    }
    combinator = next[0].trim() === '>' ? 'child' : 'descendant';
    position += next[0].length;
  }
}

/** Does `element` have every `.class` in the compound's text? */
function hasClasses(element, rest) {
  return [...rest.matchAll(/\.([\w-]+)/g)].every(([, className]) => element.classList.contains(className));
}

/** Does `element` satisfy every `[attribute]`, `[attribute="value"]` and `[attribute=value]`? */
function hasAttributes(element, rest) {
  return [...rest.matchAll(/\[([\w-]+)(?:="([^"]*)"|=([^\]"\s]+))?\]/g)].every(([, name, quoted, bare]) => {
    const actual = element.getAttribute(name);
    const expected = quoted ?? bare;
    return actual !== null && (expected === undefined || actual === expected);
  });
}

/** Does `element` match one parsed compound? `:scope` matches only `scope`. */
function matchesCompound(element, compound, scope) {
  if (compound.scope) return element === scope;
  // Text nodes are not elements, so no selector matches them.
  if (element.tag === '#text') return false;
  const tagMatches = !compound.tag || compound.tag === '*' || compound.tag === element.tag;
  const popoverMatches = !compound.popoverOpen || element.popoverOpen === true;
  return tagMatches && popoverMatches && hasClasses(element, compound.rest) && hasAttributes(element, compound.rest);
}

/**
 * Does `element` match `compounds[0..last]`, checked from the right? A child combinator steps to
 * the parent; a descendant combinator tries every ancestor in turn.
 */
function matchesCompounds(element, compounds, last, scope) {
  if (!matchesCompound(element, compounds[last], scope)) return false;
  if (last === 0) return true;
  if (compounds[last].combinator === 'child') {
    return Boolean(element.parentElement) && matchesCompounds(element.parentElement, compounds, last - 1, scope);
  }
  for (let ancestor = element.parentElement; ancestor; ancestor = ancestor.parentElement) {
    if (matchesCompounds(ancestor, compounds, last - 1, scope)) return true;
  }
  return false;
}

/**
 * Parses a comma-separated selector list (commas inside attribute values are not supported) into
 * one matcher per selector. `scope` is the element a querySelector(All) runs on; only then may a
 * selector start with `:scope`.
 */
function parseSelectorList(selectorList, scope) {
  return selectorList.split(',').map((part) => {
    const compounds = parseComplexSelector(part.trim(), scope !== undefined);
    return (element) => matchesCompounds(element, compounds, compounds.length - 1, scope);
  });
}

// Elements whose start tag has no end tag in HTML.
const VOID_ELEMENTS = new Set(['input', 'br', 'hr']);

/**
 * An element (or, with tag '#text', a text node).
 *
 * Models:
 * - the tree: `children`, `parentElement`, `appendChild`, `append`, `prepend`, `insertBefore`,
 *   `replaceChildren`, `replaceWith`, `remove`, `contains`. Moving a node detaches it from its old
 *   parent.
 * - attributes: `setAttribute`/`getAttribute`/`removeAttribute`, with `attributes` a plain object
 *   that tests may read. `className` and `id` are the `class` and `id` attributes. `data-*`
 *   attributes and `dataset` are the same values, in either direction, and `removeAttribute`
 *   removes a `data-*` attribute from `dataset` too.
 * - `hidden`: a plain property, false at first. `setAttribute('hidden', …)` (including from
 *   innerHTML) sets it to true and `removeAttribute('hidden')` sets it to false. Assigning the
 *   property does not add or remove the attribute.
 * - `textContent` and `title`: plain properties holding only what code assigned. `textContent` is
 *   NOT computed from children and setting it does not replace them; use `textOf(node)` for the
 *   text of a subtree.
 * - `innerHTML`: setting it parses the HTML into child elements (see `#parseHtml`). Reading it
 *   returns the exact string most recently assigned to THIS element, not a serialisation of the
 *   current tree.
 * - selectors: `matches`, `closest`, `querySelector`, `querySelectorAll` with tag, `.class`,
 *   `[attribute(=value)]`, `:popover-open`, child and descendant combinators, and a leading
 *   `:scope` in querySelector(All) (see parseComplexSelector). Selector syntax the fake does not
 *   model throws instead of matching.
 * - events: `addEventListener` keeps every listener; `dispatch(type, init)` delivers one event to
 *   the target and then to each ancestor (bubbling) until a listener stops propagation, and on to
 *   the document's listeners when the tree is attached to a FakeDocument (see FakeDocument).
 * - side effects tests check: `focus()` sets `focused`, `scrollIntoView()` sets `scrolledIntoView`,
 *   `showPopover()`/`hidePopover()` set `popoverOpen` (which `:popover-open` reads).
 * - layout stubs: `getBoundingClientRect()` is all zeros; `getComputedTextLength()` is 5 per char.
 * Does not model: `removeEventListener`, `isConnected`, namespaces, live collections.
 */
class FakeElement {
  constructor(tag) {
    this.tag = tag;
    this.children = [];
    this.parentElement = null;
    this.attributes = {};
    this.dataset = {};
    this.listeners = {};
    this.hidden = false;
    this.focused = false;
    this.scrolledIntoView = false;
    this.style = new FakeStyle();
    this.classList = new FakeClassList(this);
  }

  get className() {
    return this.attributes.class ?? '';
  }

  set className(value) {
    this.attributes.class = value;
  }

  get id() {
    return this.getAttribute('id');
  }

  set id(value) {
    this.setAttribute('id', value);
  }

  // ---- attributes ----

  setAttribute(name, value) {
    this.attributes[name] = String(value);
    if (name === 'hidden') this.hidden = true;
    if (name.startsWith('data-')) this.dataset[datasetKey(name)] = String(value);
  }

  /** `data-*` attributes are read from `dataset`, so `dataset.x = 'y'` shows as `data-x`. */
  getAttribute(name) {
    if (name.startsWith('data-')) return this.dataset[datasetKey(name)] ?? null;
    return this.attributes[name] ?? null;
  }

  /** The reverse of setAttribute: `hidden` turns the property off, `data-*` leaves `dataset`. */
  removeAttribute(name) {
    delete this.attributes[name];
    if (name === 'hidden') this.hidden = false;
    if (name.startsWith('data-')) delete this.dataset[datasetKey(name)];
  }

  // ---- tree ----

  #adopt(node) {
    node.remove();
    node.parentElement = this;
    return node;
  }

  appendChild(node) {
    // Adopt first: when the node is already a child of this element, adopting replaces `children`.
    this.#adopt(node);
    this.children.push(node);
    return node;
  }

  append(...nodes) {
    for (const node of nodes) this.appendChild(node);
  }

  prepend(...nodes) {
    for (const node of [...nodes].reverse()) {
      this.#adopt(node);
      this.children.unshift(node);
    }
  }

  insertBefore(node, reference) {
    if (!reference) return this.appendChild(node);
    this.#adopt(node);
    this.children.splice(this.children.indexOf(reference), 0, node);
    return node;
  }

  replaceChildren(...nodes) {
    this.children = [];
    this.append(...nodes);
  }

  replaceWith(node) {
    const parent = this.parentElement;
    if (!parent) return;
    parent.children[parent.children.indexOf(this)] = node;
    node.parentElement = parent;
  }

  /** Is `node` this element or one of its descendants? (`contains(null)` is false.) */
  contains(node) {
    for (let current = node; current; current = current.parentElement) if (current === this) return true;
    return false;
  }

  remove() {
    if (this.parentElement) this.parentElement.children = this.parentElement.children.filter((n) => n !== this);
  }

  // ---- innerHTML ----

  get innerHTML() {
    return this.html ?? '';
  }

  set innerHTML(html) {
    this.html = html;
    this.children = [];
    this.#parseHtml(html);
  }

  /**
   * A forgiving parser for the HTML the report builds with string concatenation. It splits the
   * string into tags and text; a start tag opens an element (attributes `name` or `name="value"`,
   * values entity-decoded), any end tag closes the innermost open element whatever its name, and
   * text becomes a '#text' child with decoded `textContent`. Void elements and `<x/>` do not open.
   * Comments, doctype and `>` inside attribute values are not supported.
   */
  #parseHtml(html) {
    const open = [this];
    for (const [token] of html.matchAll(/<[^>]+>|[^<]+/g)) {
      if (token.startsWith('</')) open.pop();
      else if (token.startsWith('<')) this.#parseStartTag(token, open);
      else open.at(-1).appendChild(Object.assign(new FakeElement('#text'), { textContent: decodeEntities(token) }));
    }
  }

  #parseStartTag(token, open) {
    const tag = token.match(/^<([\w-]+)/)?.[1];
    if (!tag) return;
    const element = new FakeElement(tag);
    for (const [, name, value] of token.slice(tag.length + 1, -1).matchAll(/([\w-]+)(?:="([^"]*)")?/g)) {
      element.setAttribute(name, decodeEntities(value ?? ''));
    }
    open.at(-1).appendChild(element);
    if (!token.endsWith('/>') && !VOID_ELEMENTS.has(tag)) open.push(element);
  }

  // ---- selectors ----

  /** A comma-separated list of selectors; see parseComplexSelector for what each may contain. */
  matches(selectorList) {
    const matchers = parseSelectorList(selectorList, undefined);
    return matchers.some((matches) => matches(this));
  }

  closest(selectorList) {
    const matchers = parseSelectorList(selectorList, undefined);
    for (let node = this; node; node = node.parentElement) if (matchers.some((matches) => matches(node))) return node;
    return null;
  }

  /**
   * Matching descendants in document order (the element itself is not included). A selector may
   * start with `:scope`, which matches only this element (so `:scope > x` is a direct child).
   * As in a browser, the other compounds may match ancestors outside this element.
   */
  querySelectorAll(selectorList) {
    const matchers = parseSelectorList(selectorList, this);
    return descendantsOf(this).filter((node) => matchers.some((matches) => matches(node)));
  }

  querySelector(selector) {
    return this.querySelectorAll(selector)[0] ?? null;
  }

  // ---- events ----

  addEventListener(type, listener) {
    (this.listeners[type] ??= []).push(listener);
  }

  /**
   * Delivers a FakeEvent to this element, then each ancestor, and returns it for inspection. When
   * the event bubbles out of a FakeDocument's `<html>` without being stopped, it goes on to that
   * document's listeners, as in a browser. A detached tree never reaches any document.
   */
  dispatch(type, init = {}) {
    const event = new FakeEvent(type, this, init);
    let root = this;
    for (let node = this; node && !event.propagationStopped; node = node.parentElement) {
      for (const listener of node.listeners[type] ?? []) listener(event);
      root = node;
    }
    if (!event.propagationStopped) root.ownerDocumentOfRoot?.deliver(event);
    return event;
  }

  // ---- recorded side effects and layout stubs ----

  focus() {
    this.focused = true;
  }

  scrollIntoView() {
    this.scrolledIntoView = true;
  }

  showPopover() {
    this.popoverOpen = true;
  }

  hidePopover() {
    this.popoverOpen = false;
  }

  getBoundingClientRect() {
    return { x: 0, y: 0, left: 0, top: 0, right: 0, bottom: 0, width: 0, height: 0 };
  }

  getComputedTextLength() {
    return (this.textContent || '').length * 5;
  }
}

/** Every element below `node`, depth first in document order. */
function descendantsOf(node) {
  return node.children.flatMap((child) => [child, ...descendantsOf(child)]);
}

/** The text of a subtree: the node's own `textContent` followed by its children's, in order. */
function textOf(node) {
  return (node.textContent || '') + node.children.map(textOf).join('');
}

/** The report's `el(tag, cls)` helper, made with the fake: an element with that class. */
function el(tag, className) {
  const element = new FakeElement(tag);
  element.className = className || '';
  return element;
}

/** The report's `svgEl(tag, attributes)` helper: an element with those attributes set. */
function svgEl(tag, attributes) {
  const element = new FakeElement(tag);
  for (const [name, value] of Object.entries(attributes || {})) element.setAttribute(name, value);
  return element;
}

/**
 * The `document` global: `<html>` (documentElement) holding `<body>`.
 *
 * Models: element and text node creation, `getElementById` and `querySelector(All)` over the whole
 * tree, `document.fonts.ready` (a thenable that never settles), and document-level listeners
 * (the report uses them to dismiss popups and highlights on an outside click or Escape). Those
 * listeners run for every event dispatched on an element inside this document's tree that no
 * listener on the way up stopped, after the element's own ancestors; `dispatch(type, init)` calls
 * them directly for an event that happened outside the report (`init.target` says where).
 * An element's tree belongs to this document only while it hangs below `documentElement`.
 * Does not model: `removeEventListener`, `activeElement`, `readyState`.
 */
class FakeDocument {
  constructor() {
    this.documentElement = el('html');
    this.body = el('body');
    this.documentElement.appendChild(this.body);
    // Lets an event bubbling out of <html> find this document (see FakeElement.dispatch).
    this.documentElement.ownerDocumentOfRoot = this;
    this.fonts = { ready: { then() {} } };
    this.listeners = {};
  }

  createElement(tag) {
    return el(tag);
  }

  createElementNS(_namespace, tag) {
    return el(tag);
  }

  createTextNode(text) {
    return Object.assign(el('#text'), { textContent: text });
  }

  getElementById(id) {
    return descendantsOf(this.documentElement).find((node) => node.id === id) ?? null;
  }

  querySelectorAll(selector) {
    return this.documentElement.querySelectorAll(selector);
  }

  querySelector(selector) {
    return this.documentElement.querySelector(selector);
  }

  addEventListener(type, listener) {
    (this.listeners[type] ??= []).push(listener);
  }

  /** Calls every document listener for `type` with a FakeEvent; `init.target` says where it happened. */
  dispatch(type, init = {}) {
    return this.deliver(new FakeEvent(type, init.target, init));
  }

  /** Runs every document listener for the event (stopPropagation does not skip listeners on the same node). */
  deliver(event) {
    for (const listener of this.listeners[event.type] ?? []) listener(event);
    return event;
  }
}

module.exports = {
  FakeDocument,
  FakeElement,
  FakeEvent,
  FakeStyle,
  decodeEntities,
  descendantsOf,
  el,
  svgEl,
  textOf,
};
