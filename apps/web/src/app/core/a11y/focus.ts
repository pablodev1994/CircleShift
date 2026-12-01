const FOCUSABLE = 'a[href], button, input, select, textarea, [tabindex]';

/** Focuses an element, making it focusable from script (not from Tab) first if it is not. */
export function focusElement(element: HTMLElement): void {
  if (!element.matches(FOCUSABLE)) {
    element.setAttribute('tabindex', '-1');
  }
  element.focus();
}

/**
 * Focuses the first element matching `selector` as soon as it is rendered,
 * for content that appears after data loads. Resolves `false` if nothing
 * matched within `timeoutMs`.
 */
export function focusWhenPresent(selector: string, timeoutMs = 3000, root: ParentNode = document): Promise<boolean> {
  const tryFocus = (): boolean => {
    const element = root.querySelector<HTMLElement>(selector);
    if (!element) {
      return false;
    }
    focusElement(element);
    return true;
  };

  return new Promise((resolve) => {
    // Let the current change detection pass render first.
    requestAnimationFrame(() => {
      if (tryFocus()) {
        resolve(true);
        return;
      }
      const observer = new MutationObserver(() => {
        if (tryFocus()) {
          finish(true);
        }
      });
      const timer = setTimeout(() => finish(false), timeoutMs);
      const finish = (focused: boolean): void => {
        observer.disconnect();
        clearTimeout(timer);
        resolve(focused);
      };
      observer.observe(document.body, { childList: true, subtree: true });
    });
  });
}
