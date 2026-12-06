// A small, deterministic stand-in for the browser DOM, for unit tests of the report's JavaScript.
//
// The unit tests run slices of the real report template in `node:vm` (see report-template.ts).
// That code builds elements, reads and writes attributes, sets innerHTML, adds listeners and
// queries the tree. This file models exactly those parts of the DOM and nothing else: there is no
// layout, no CSS, no rendering and no timing. Everything is synchronous and in memory, so a test
// that passes once passes every time.
//
// What a test can rely on, and where the fake deliberately differs from a browser, is written on
// each class below. When the report starts using a DOM feature that is not here, add it here, with
// a comment, rather than in a test file.

/** Turns the five entities that the report's `esc` produces back into characters. */
export function decodeEntities(text: string): string {
  return text
    .replaceAll('&quot;', '"')
    .replaceAll('&#39;', "'")
    .replaceAll('&lt;', '<')
    .replaceAll('&gt;', '>')
    .replaceAll('&amp;', '&');
}

/** `data-step-id` -> `stepId`, the way the browser names dataset keys. */
function datasetKey(attributeName: string): string {
  return attributeName.slice('data-'.length).replace(/-([a-z])/g, (_match, letter: string) => letter.toUpperCase());
}

/**
 * An element's inline style.
 *
 * Models: `setProperty`, `getPropertyValue` and `removeProperty` for any property name (custom
 * properties such as `--coverage-list-size` included), and plain assignment such as `style.width`.
 * Does not model: CSS parsing, shorthands, or any link between `setProperty('width')` and
 * `style.width`. A value that was never set reads as ''.
 */
export class FakeStyle {
  // Plain assignment (`style.width = '10px'`) adds an own property, as the report's code expects.
  [property: string]: unknown;

  #properties = new Map<string, string>();

  setProperty(name: string, value: unknown): void {
    this.#properties.set(name, String(value));
  }

  getPropertyValue(name: string): string {
    return this.#properties.get(name) ?? '';
  }

  removeProperty(name: string): void {
    this.#properties.delete(name);
  }
}

/**
 * The class list of one element, read from and written to its `class` attribute.
 *
 * Models: `contains`, `add`, `remove` and `toggle(name, force)`. The attribute is kept as single
 * spaces between names with no leading or trailing space, so tests may compare `className` exactly.
 */
export class FakeClassList {
  #element: FakeElement;

  constructor(element: FakeElement) {
    this.#element = element;
  }

  #names(): string[] {
    return this.#element.className.split(' ').filter(Boolean);
  }

  contains(name: string): boolean {
    return this.#names().includes(name);
  }

  add(name: string): void {
    if (!this.contains(name)) this.#element.className = [...this.#names(), name].join(' ');
  }

  remove(name: string): void {
    this.#element.className = this.#names()
      .filter((existing) => existing !== name)
      .join(' ');
  }

  /** Adds or removes `name` and returns whether it is now present; `force` decides when given. */
  toggle(name: string, force?: boolean): boolean {
    const present = force ?? !this.contains(name);
    if (present) this.add(name);
    else this.remove(name);
    return present;
  }
}

/** Extra fields a test gives an event; they are copied onto it. */
export interface FakeEventInit {
  key?: string;
  relatedTarget?: FakeElement | null;
  target?: FakeElement;
}

export type FakeListener = (event: FakeEvent) => void;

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
export class FakeEvent {
  type: string;
  target: FakeElement | undefined;
  defaultPrevented = false;
  propagationStopped = false;
  key?: string;
  relatedTarget?: FakeElement | null;

  constructor(type: string, target: FakeElement | undefined, init: FakeEventInit = {}) {
    this.type = type;
    this.target = target;
    Object.assign(this, init);
  }

  preventDefault(): void {
    this.defaultPrevented = true;
  }

  stopPropagation(): void {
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

/** One parsed compound selector and the combinator that joins it to the compound on its left. */
interface Compound {
  /** Undefined on the leftmost compound. */
  combinator: 'child' | 'descendant' | undefined;
  scope: boolean;
  /** The tag name or `*`; undefined when the compound names no tag. */
  tag: string | undefined;
  /** The `.class` and `[attribute]` parts, as written. */
  rest: string;
  popoverOpen: boolean;
}

/** Thrown for selector syntax the fake does not model, so a test never matches by accident. */
function unsupportedSelector(selector: string, why: string): Error {
  return new Error(`fake-dom does not model the selector ${JSON.stringify(selector)}: ${why}.`);
}

/** Reads the sticky `pattern` at `position` in `text`, or returns null. */
function readAt(pattern: RegExp, text: string, position: number): RegExpExecArray | null {
  pattern.lastIndex = position;
  const match = pattern.exec(text);
  return match && match[0] !== '' ? match : null;
}

/** The compound that COMPOUND_SELECTOR matched. */
function compoundOf(match: RegExpExecArray, combinator: Compound['combinator']): Compound {
  // A named group that did not take part in the match is undefined.
  const groups: Partial<Record<string, string>> = match.groups ?? {};
  return {
    combinator,
    scope: groups.scope !== undefined,
    tag: groups.tag,
    rest: groups.rest ?? '',
    popoverOpen: groups.popoverOpen !== undefined,
  };
}

/**
 * Parses one complex selector: compounds (see COMPOUND_SELECTOR) joined by child (`>`) or
 * descendant (whitespace) combinators. Returns the compounds leftmost first, each with the
 * combinator that joins it to the compound on its left (`combinator` is undefined on the first).
 * Throws for everything else, among it `~` and `+`, `#id`, and every pseudo-class except
 * `:popover-open` and a leading `:scope`, which is allowed only when `allowScope` is true (inside
 * querySelector(All), where it stands for the element being queried).
 */
function parseComplexSelector(selector: string, allowScope: boolean): Compound[] {
  const compounds: Compound[] = [];
  let position = 0;
  let combinator: Compound['combinator'];
  for (;;) {
    const match = readAt(COMPOUND_SELECTOR, selector, position);
    if (!match) {
      const rest = JSON.stringify(selector.slice(position));
      throw unsupportedSelector(selector, `expected a tag, .class, [attribute] or :popover-open compound at ${rest}`);
    }
    const compound = compoundOf(match, combinator);
    if (compound.scope && (compounds.length > 0 || !allowScope)) {
      throw unsupportedSelector(selector, ':scope is only modelled first, in querySelector(All)');
    }
    compounds.push(compound);
    position += match[0].length;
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
function hasClasses(element: FakeElement, rest: string): boolean {
  return [...rest.matchAll(/\.([\w-]+)/g)].every(([, className = '']) => element.classList.contains(className));
}

/** Does `element` satisfy every `[attribute]`, `[attribute="value"]` and `[attribute=value]`? */
function hasAttributes(element: FakeElement, rest: string): boolean {
  return [...rest.matchAll(/\[([\w-]+)(?:="([^"]*)"|=([^\]"\s]+))?\]/g)].every(
    ([, name = '', quoted, bare]: (string | undefined)[]) => {
      const actual = element.getAttribute(name);
      const expected = quoted ?? bare;
      return actual !== null && (expected === undefined || actual === expected);
    },
  );
}

/** Does `element` match one parsed compound? `:scope` matches only `scope`. */
function matchesCompound(element: FakeElement, compound: Compound, scope: FakeElement | undefined): boolean {
  if (compound.scope) return element === scope;
  // Text nodes are not elements, so no selector matches them.
  if (element.tag === '#text') return false;
  const tagMatches = compound.tag === undefined || compound.tag === '*' || compound.tag === element.tag;
  const popoverMatches = !compound.popoverOpen || element.popoverOpen;
  return tagMatches && popoverMatches && hasClasses(element, compound.rest) && hasAttributes(element, compound.rest);
}

/**
 * Does `element` match `compounds[0..last]`, checked from the right? A child combinator steps to
 * the parent; a descendant combinator tries every ancestor in turn.
 */
function matchesCompounds(
  element: FakeElement,
  compounds: Compound[],
  last: number,
  scope: FakeElement | undefined,
): boolean {
  const compound = compounds[last];
  if (!matchesCompound(element, compound, scope)) return false;
  if (last === 0) return true;
  if (compound.combinator === 'child') {
    return element.parentElement !== null && matchesCompounds(element.parentElement, compounds, last - 1, scope);
  }
  for (let ancestor = element.parentElement; ancestor; ancestor = ancestor.parentElement) {
    if (matchesCompounds(ancestor, compounds, last - 1, scope)) return true;
  }
  return false;
}

type Matcher = (element: FakeElement) => boolean;

/**
 * Parses a comma-separated selector list (commas inside attribute values are not supported) into
 * one matcher per selector. `scope` is the element a querySelector(All) runs on; only then may a
 * selector start with `:scope`.
 */
function parseSelectorList(selectorList: string, scope: FakeElement | undefined): Matcher[] {
  return selectorList.split(',').map((part) => {
    const compounds = parseComplexSelector(part.trim(), scope !== undefined);
    return (element) => matchesCompounds(element, compounds, compounds.length - 1, scope);
  });
}

// Elements whose start tag has no end tag in HTML.
const VOID_ELEMENTS = new Set(['input', 'br', 'hr']);

/** What getBoundingClientRect returns: always all zeros, as there is no layout. */
export interface FakeRect {
  x: number;
  y: number;
  left: number;
  top: number;
  right: number;
  bottom: number;
  width: number;
  height: number;
}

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
 * - `textContent` and `title`: hold only what code assigned ('' until then; `textContent` turns
 *   what it is given into a string). `textContent` is NOT computed from children and setting it does not replace them; use
 *   `textOf(node)` for the text of a subtree.
 * - `disabled` and `scrollTop`: plain properties (false and 0 at first) that nothing else reads.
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
 *
 * The report's own code may also put properties of its own on an element (it runs untyped in
 * node:vm); tests do not read those.
 */
export class FakeElement {
  tag: string;
  children: FakeElement[] = [];
  parentElement: FakeElement | null = null;
  attributes: Partial<Record<string, string>> = {};
  dataset: Partial<Record<string, string>> = {};
  listeners: Partial<Record<string, FakeListener[]>> = {};
  hidden = false;
  focused = false;
  scrolledIntoView = false;
  popoverOpen = false;
  open = false;
  disabled = false;
  scrollTop = 0;
  title = '';
  style = new FakeStyle();
  classList: FakeClassList = new FakeClassList(this);
  /** Set on a FakeDocument's `<html>` only: the document an event bubbling out of it goes on to. */
  ownerDocumentOfRoot: FakeDocument | null = null;
  #html = '';
  #text = '';

  constructor(tag: string) {
    this.tag = tag;
  }

  /** What code last assigned, as a string ('' for null or undefined, as in a browser). */
  get textContent(): string {
    return this.#text;
  }

  set textContent(value: string | number | null | undefined) {
    this.#text = value === null || value === undefined ? '' : String(value);
  }

  get className(): string {
    return this.attributes.class ?? '';
  }

  set className(value: string) {
    this.attributes.class = value;
  }

  /** The `id` attribute; '' when there is none, as in a browser. */
  get id(): string {
    return this.getAttribute('id') ?? '';
  }

  set id(value: string) {
    this.setAttribute('id', value);
  }

  // ---- attributes ----

  setAttribute(name: string, value: unknown): void {
    this.attributes[name] = String(value);
    if (name === 'hidden') this.hidden = true;
    if (name.startsWith('data-')) this.dataset[datasetKey(name)] = String(value);
  }

  /** `data-*` attributes are read from `dataset`, so `dataset.x = 'y'` shows as `data-x`. */
  getAttribute(name: string): string | null {
    if (name.startsWith('data-')) return this.dataset[datasetKey(name)] ?? null;
    return this.attributes[name] ?? null;
  }

  /** The reverse of setAttribute: `hidden` turns the property off, `data-*` leaves `dataset`. */
  removeAttribute(name: string): void {
    Reflect.deleteProperty(this.attributes, name);
    if (name === 'hidden') this.hidden = false;
    if (name.startsWith('data-')) Reflect.deleteProperty(this.dataset, datasetKey(name));
  }

  // ---- tree ----

  #adopt(node: FakeElement): FakeElement {
    node.remove();
    node.parentElement = this;
    return node;
  }

  appendChild(node: FakeElement): FakeElement {
    // Adopt first: when the node is already a child of this element, adopting replaces `children`.
    this.#adopt(node);
    this.children.push(node);
    return node;
  }

  append(...nodes: FakeElement[]): void {
    for (const node of nodes) this.appendChild(node);
  }

  prepend(...nodes: FakeElement[]): void {
    for (const node of [...nodes].reverse()) {
      this.#adopt(node);
      this.children.unshift(node);
    }
  }

  insertBefore(node: FakeElement, reference: FakeElement | null): FakeElement {
    if (!reference) return this.appendChild(node);
    this.#adopt(node);
    this.children.splice(this.children.indexOf(reference), 0, node);
    return node;
  }

  replaceChildren(...nodes: FakeElement[]): void {
    this.children = [];
    this.append(...nodes);
  }

  replaceWith(node: FakeElement): void {
    const parent = this.parentElement;
    if (!parent) return;
    parent.children[parent.children.indexOf(this)] = node;
    node.parentElement = parent;
  }

  /** Is `node` this element or one of its descendants? (`contains(null)` is false.) */
  contains(node: FakeElement | null): boolean {
    for (let current = node; current; current = current.parentElement) if (current === this) return true;
    return false;
  }

  remove(): void {
    if (this.parentElement) this.parentElement.children = this.parentElement.children.filter((n) => n !== this);
  }

  // ---- innerHTML ----

  get innerHTML(): string {
    return this.#html;
  }

  set innerHTML(html: string) {
    this.#html = html;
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
  #parseHtml(html: string): void {
    const open: FakeElement[] = [this];
    // An end tag with nothing left open closes nothing; text and tags then go to this element.
    const innermost = (): FakeElement => open.at(-1) ?? this;
    for (const [token] of html.matchAll(/<[^>]+>|[^<]+/g)) {
      if (token.startsWith('</')) open.pop();
      else if (token.startsWith('<')) this.#parseStartTag(token, innermost(), open);
      else innermost().appendChild(textNode(decodeEntities(token)));
    }
  }

  #parseStartTag(token: string, parent: FakeElement, open: FakeElement[]): void {
    const tag = /^<([\w-]+)/.exec(token)?.[1];
    if (tag === undefined) return;
    const element = new FakeElement(tag);
    for (const attribute of token.slice(tag.length + 1, -1).matchAll(/([\w-]+)(?:="([^"]*)")?/g)) {
      // The value group is undefined for a bare attribute such as `hidden`.
      const [, name = '', value = '']: (string | undefined)[] = attribute;
      element.setAttribute(name, decodeEntities(value));
    }
    parent.appendChild(element);
    if (!token.endsWith('/>') && !VOID_ELEMENTS.has(tag)) open.push(element);
  }

  // ---- selectors ----

  /** A comma-separated list of selectors; see parseComplexSelector for what each may contain. */
  matches(selectorList: string): boolean {
    const matchers = parseSelectorList(selectorList, undefined);
    return matchers.some((matches) => matches(this));
  }

  closest(selectorList: string): FakeElement | null {
    const matchers = parseSelectorList(selectorList, undefined);
    for (const node of this.#selfAndAncestors()) if (matchers.some((matches) => matches(node))) return node;
    return null;
  }

  /**
   * Matching descendants in document order (the element itself is not included). A selector may
   * start with `:scope`, which matches only this element (so `:scope > x` is a direct child).
   * As in a browser, the other compounds may match ancestors outside this element.
   */
  querySelectorAll(selectorList: string): FakeElement[] {
    const matchers = parseSelectorList(selectorList, this);
    return descendantsOf(this).filter((node) => matchers.some((matches) => matches(node)));
  }

  querySelector(selector: string): FakeElement | null {
    return this.querySelectorAll(selector)[0] ?? null;
  }

  // ---- events ----

  addEventListener(type: string, listener: FakeListener): void {
    (this.listeners[type] ??= []).push(listener);
  }

  /**
   * Delivers a FakeEvent to this element, then each ancestor, and returns it for inspection. When
   * the event bubbles out of a FakeDocument's `<html>` without being stopped, it goes on to that
   * document's listeners, as in a browser. A detached tree never reaches any document.
   */
  dispatch(type: string, init: FakeEventInit = {}): FakeEvent {
    const event = new FakeEvent(type, this, init);
    let root: FakeElement | undefined;
    for (const node of this.#selfAndAncestors()) {
      for (const listener of node.listeners[type] ?? []) listener(event);
      root = node;
      if (event.propagationStopped) return event;
    }
    root?.ownerDocumentOfRoot?.deliver(event);
    return event;
  }

  /**
   * This element, then its parent, and so on up. Lazy: each parent is read only after the caller
   * has handled the node below it, so a listener that moves an element changes the rest of the path.
   */
  *#selfAndAncestors(): Generator<FakeElement> {
    yield this;
    for (let ancestor = this.parentElement; ancestor; ancestor = ancestor.parentElement) yield ancestor;
  }

  // ---- recorded side effects and layout stubs ----

  focus(): void {
    this.focused = true;
  }

  scrollIntoView(): void {
    this.scrolledIntoView = true;
  }

  showPopover(): void {
    this.popoverOpen = true;
  }

  hidePopover(): void {
    this.popoverOpen = false;
  }

  getBoundingClientRect(): FakeRect {
    return { x: 0, y: 0, left: 0, top: 0, right: 0, bottom: 0, width: 0, height: 0 };
  }

  getComputedTextLength(): number {
    return this.textContent.length * 5;
  }
}

/** A '#text' node holding `text`. */
function textNode(text: string): FakeElement {
  const node = new FakeElement('#text');
  node.textContent = text;
  return node;
}

/** Every element below `node`, depth first in document order. */
export function descendantsOf(node: FakeElement): FakeElement[] {
  return node.children.flatMap((child) => [child, ...descendantsOf(child)]);
}

/** The text of a subtree: the node's own `textContent` followed by its children's, in order. */
export function textOf(node: FakeElement): string {
  return node.textContent + node.children.map(textOf).join('');
}

/** The report's `el(tag, cls)` helper, made with the fake: an element with that class. */
export function el(tag: string, className?: string): FakeElement {
  const element = new FakeElement(tag);
  element.className = className ?? '';
  return element;
}

/** The report's `svgEl(tag, attributes)` helper: an element with those attributes set. */
export function svgEl(tag: string, attributes?: Record<string, unknown>): FakeElement {
  const element = new FakeElement(tag);
  for (const [name, value] of Object.entries(attributes ?? {})) element.setAttribute(name, value);
  return element;
}

/**
 * The first element below `root` that matches `selector`, for a test that needs it to be there:
 * throws a clear error when nothing matches, where querySelector would return null.
 */
export function queryOne(root: FakeElement, selector: string): FakeElement {
  const found = root.querySelector(selector);
  if (!found) throw new Error(`Nothing matches ${JSON.stringify(selector)}.`);
  return found;
}

/** A thenable that never settles: `document.fonts.ready` in a page whose fonts never load. */
interface NeverSettles {
  then(): void;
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
export class FakeDocument {
  documentElement: FakeElement = el('html');
  body: FakeElement = el('body');
  fonts: { ready: NeverSettles } = {
    ready: {
      then() {
        // Never calls back: the fonts never finish loading.
      },
    },
  };
  listeners: Partial<Record<string, FakeListener[]>> = {};

  constructor() {
    this.documentElement.appendChild(this.body);
    // Lets an event bubbling out of <html> find this document (see FakeElement.dispatch).
    this.documentElement.ownerDocumentOfRoot = this;
  }

  createElement(tag: string): FakeElement {
    return el(tag);
  }

  createElementNS(_namespace: string, tag: string): FakeElement {
    return el(tag);
  }

  createTextNode(text: string): FakeElement {
    return textNode(text);
  }

  getElementById(id: string): FakeElement | null {
    return descendantsOf(this.documentElement).find((node) => node.id === id) ?? null;
  }

  querySelectorAll(selector: string): FakeElement[] {
    return this.documentElement.querySelectorAll(selector);
  }

  querySelector(selector: string): FakeElement | null {
    return this.documentElement.querySelector(selector);
  }

  addEventListener(type: string, listener: FakeListener): void {
    (this.listeners[type] ??= []).push(listener);
  }

  /** Calls every document listener for `type` with a FakeEvent; `init.target` says where it happened. */
  dispatch(type: string, init: FakeEventInit & { target: FakeElement }): FakeEvent {
    return this.deliver(new FakeEvent(type, init.target, init));
  }

  /** Runs every document listener for the event (stopPropagation does not skip listeners on the same node). */
  deliver(event: FakeEvent): FakeEvent {
    for (const listener of this.listeners[event.type] ?? []) listener(event);
    return event;
  }
}
