// Unit tests for the fake DOM itself (support/fake-dom.ts). The report tests can only be trusted if
// the fake either behaves like the browser or refuses loudly, so these pin both halves.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { FakeDocument, el, type FakeElement } from './support/fake-dom.ts';

/** <div.outer><section.middle><p.inner data-kind="x"></p></section></div> */
function nestedTree(): { outer: FakeElement; middle: FakeElement; inner: FakeElement } {
  const outer = el('div', 'outer');
  const middle = el('section', 'middle');
  const inner = el('p', 'inner');
  inner.setAttribute('data-kind', 'x');
  middle.appendChild(inner);
  outer.appendChild(middle);
  return { outer, middle, inner };
}

test('selector syntax the fake does not model throws instead of matching', () => {
  const { outer, inner } = nestedTree();
  for (const selector of ['#id', 'p:hover', '.middle ~ p', '.middle + p', 'p:not(.x)', '']) {
    assert.throws(() => outer.querySelectorAll(selector), /does not model the selector/, selector);
    assert.throws(() => inner.matches(selector), /does not model the selector/, selector);
  }
  // :scope only means something for a query; elsewhere it is refused, not treated as "anything".
  assert.throws(() => inner.matches(':scope > p'), /does not model the selector/);
  assert.throws(() => inner.closest(':scope'), /does not model the selector/);
});

test(':scope > x finds direct children only; a space finds any descendant', () => {
  const { outer, middle, inner } = nestedTree();
  assert.equal(outer.querySelector(':scope > .inner'), null);
  assert.equal(outer.querySelector(':scope > .middle'), middle);
  assert.equal(middle.querySelector(':scope > .inner'), inner);
  assert.equal(outer.querySelector('.outer .inner'), inner);
  assert.equal(outer.querySelector('.outer > .inner'), null);
  assert.equal(outer.querySelector('div > section > p[data-kind="x"]'), inner);
});

test(':popover-open follows showPopover and hidePopover', () => {
  const popup = el('section', 'popup');
  assert.equal(popup.matches(':popover-open'), false);
  popup.showPopover();
  assert.equal(popup.matches('.popup:popover-open'), true);
  popup.hidePopover();
  assert.equal(popup.matches(':popover-open'), false);
});

test('removeAttribute undoes setAttribute for hidden and data attributes', () => {
  const node = el('div');
  node.setAttribute('hidden', '');
  node.setAttribute('data-copy-state', 'copied');
  node.removeAttribute('hidden');
  node.removeAttribute('data-copy-state');
  assert.equal(node.hidden, false);
  assert.equal(node.dataset.copyState, undefined);
  assert.equal(node.getAttribute('data-copy-state'), null);
  assert.equal(node.matches('[data-copy-state]'), false);
});

test('element events reach document listeners unless stopped, and never from a detached tree', () => {
  const page = new FakeDocument();
  const seen: (FakeElement | undefined)[] = [];
  page.addEventListener('click', (event) => seen.push(event.target));
  const { outer, inner } = nestedTree();

  inner.dispatch('click');
  assert.deepEqual(seen, [], 'a detached tree has no document');

  page.body.appendChild(outer);
  inner.dispatch('click');
  assert.deepEqual(seen, [inner]);

  outer.addEventListener('click', (event) => {
    event.stopPropagation();
  });
  const stopped = inner.dispatch('click');
  assert.equal(stopped.propagationStopped, true);
  assert.deepEqual(seen, [inner]);
});
