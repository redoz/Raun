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
 * Does not model: capture phase, `currentTarget`, default actions. In particular a keydown on a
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

/**
 * Does `element` match one simple selector: an optional tag, any number of `.class`, and any
 * number of `[attribute]`, `[attribute="value"]` or `[attribute=value]`?
 * Pseudo-classes, `#id`, descendant (space) combinators and `~`/`+` are not supported; a selector
 * using them is not an error, those parts are simply ignored.
 */
function matchesSimpleSelector(element, selector) {
  const tag = selector.match(/^[a-z][\w-]*/i);
  if (tag && tag[0] !== element.tag) return false;
  for (const [, className] of selector.matchAll(/\.([\w-]+)/g)) {
    if (!element.classList.contains(className)) return false;
  }
  for (const [, name, quoted, bare] of selector.matchAll(/\[([\w-]+)(?:="([^"]*)"|=([^\]"]*))?\]/g)) {
    const actual = element.getAttribute(name);
    const expected = quoted ?? bare;
    if (actual === null || (expected !== undefined && actual !== expected)) return false;
  }
  return true;
}

/** Simple selectors joined by `parent > child` combinators, checked from the right. */
function matchesChildSelector(element, selector) {
  const [parent, ...rest] = selector.split(' > ');
  if (rest.length === 0) return matchesSimpleSelector(element, parent);
  const child = rest.join(' > ');
  return matchesChildSelector(element, child) && Boolean(element.parentElement?.matches(parent));
}

// Elements whose start tag has no end tag in HTML.
const VOID_ELEMENTS = new Set(['input', 'br', 'hr']);

/**
 * An element (or, with tag '#text', a text node).
 *
 * Models:
 * - the tree: `children`, `parentElement`, `appendChild`, `append`, `prepend`, `insertBefore`,
 *   `replaceChildren`, `replaceWith`, `remove`. Moving a node detaches it from its old parent.
 * - attributes: `setAttribute`/`getAttribute`/`removeAttribute`, with `attributes` a plain object
 *   that tests may read. `className` and `id` are the `class` and `id` attributes. `data-*`
 *   attributes and `dataset` are the same values, in either direction.
 * - `hidden`: a plain property, false at first. `setAttribute('hidden', …)` (including from
 *   innerHTML) sets it to true; nothing turns it back except assigning `hidden = false`.
 * - `textContent` and `title`: plain properties holding only what code assigned. `textContent` is
 *   NOT computed from children and setting it does not replace them; use `textOf(node)` for the
 *   text of a subtree.
 * - `innerHTML`: setting it parses the HTML into child elements (see `#parseHtml`). Reading it
 *   returns the exact string most recently assigned to THIS element, not a serialisation of the
 *   current tree.
 * - selectors: `matches`, `closest`, `querySelector`, `querySelectorAll` (see matchesSimpleSelector).
 * - events: `addEventListener` keeps every listener; `dispatch(type, init)` delivers one event to
 *   the target and then to each ancestor (bubbling) until a listener stops propagation.
 * - side effects tests check: `focus()` sets `focused`, `scrollIntoView()` sets `scrolledIntoView`,
 *   `showPopover()` sets `popoverOpen`.
 * - layout stubs: `getBoundingClientRect()` is all zeros; `getComputedTextLength()` is 5 per char.
 * Does not model: `removeEventListener`, `contains`, `isConnected`, namespaces, live collections.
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

  removeAttribute(name) {
    delete this.attributes[name];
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

  /** A comma-separated list of selectors; see matchesSimpleSelector for what each may contain. */
  matches(selectorList) {
    return selectorList.split(',').some((selector) => matchesChildSelector(this, selector.trim()));
  }

  closest(selector) {
    for (let node = this; node; node = node.parentElement) if (node.matches(selector)) return node;
    return null;
  }

  /** Matching descendants in document order (the element itself is not included). */
  querySelectorAll(selector) {
    return descendantsOf(this).filter((node) => node.matches(selector));
  }

  querySelector(selector) {
    return this.querySelectorAll(selector)[0] ?? null;
  }

  // ---- events ----

  addEventListener(type, listener) {
    (this.listeners[type] ??= []).push(listener);
  }

  /** Delivers a FakeEvent to this element, then its ancestors, and returns it for inspection. */
  dispatch(type, init = {}) {
    const event = new FakeEvent(type, this, init);
    for (let node = this; node && !event.propagationStopped; node = node.parentElement) {
      for (const listener of node.listeners[type] ?? []) listener(event);
    }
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
 * tree, `document.fonts.ready` (a thenable that never settles), and document-level listeners,
 * which `dispatch(type, init)` calls directly (they stand for listeners that dismiss popups on an
 * outside click or Escape). Events dispatched on elements do NOT reach document listeners.
 * Does not model: `removeEventListener`, `activeElement`, `readyState`.
 */
class FakeDocument {
  constructor() {
    this.documentElement = el('html');
    this.body = el('body');
    this.documentElement.appendChild(this.body);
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
    const event = new FakeEvent(type, init.target, init);
    for (const listener of this.listeners[type] ?? []) listener(event);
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
