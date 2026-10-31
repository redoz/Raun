// Properties the report's script stores on its own elements, beyond the standard DOM.
// Tests read them inside page.evaluate callbacks to wait for the report's animations.

/** A scenario card (`.card`). */
export interface CardElement extends HTMLElement {
  /** The running open/close animation of the card's body; undefined when none runs. */
  scenarioAnimation?: Animation | null;
  /** Work the card deferred while collapsed; run when it opens. */
  openHooks?: (() => void)[];
}

/** A step row (`.step-entry`). */
export interface StepRowElement extends HTMLElement {
  /** The running expand/collapse animation of the row's evidence; undefined when none runs. */
  stepAnimation?: Animation | null;
}
