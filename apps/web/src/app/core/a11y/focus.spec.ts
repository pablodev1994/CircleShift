import { focusElement, focusWhenPresent } from './focus';

describe('focus helpers', () => {
  let host: HTMLElement;

  beforeEach(() => {
    host = document.createElement('div');
    document.body.appendChild(host);
  });

  afterEach(() => host.remove());

  it('makes a heading focusable from script only, then focuses it', () => {
    host.innerHTML = '<h1>Members</h1>';
    const heading = host.querySelector('h1') as HTMLElement;

    focusElement(heading);

    expect(heading.getAttribute('tabindex')).toBe('-1');
    expect(document.activeElement).toBe(heading);
  });

  it('leaves the tab order of controls alone', () => {
    host.innerHTML = '<button type="button">Save</button>';
    const button = host.querySelector('button') as HTMLElement;

    focusElement(button);

    expect(button.hasAttribute('tabindex')).toBeFalse();
    expect(document.activeElement).toBe(button);
  });

  it('waits for content that renders after data loads', async () => {
    const focused = focusWhenPresent('#late-title', 1000, host);
    setTimeout(() => (host.innerHTML = '<h2 id="late-title">Blocked members</h2>'), 30);

    expect(await focused).toBeTrue();
    expect(document.activeElement?.id).toBe('late-title');
  });

  it('gives up when nothing appears in time', async () => {
    expect(await focusWhenPresent('#never', 50, host)).toBeFalse();
  });
});
