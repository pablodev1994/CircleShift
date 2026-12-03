import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { AvailabilityEditor } from './availability-editor';

const URL = '/api/v1/members/me/availability';

describe('AvailabilityEditor', () => {
  let fixture: ComponentFixture<AvailabilityEditor>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }

  async function render(week = { timeZoneId: 'Europe/Madrid', windows: [{ day: 'monday', start: '13:00', end: '15:00' }] }): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [AvailabilityEditor],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    fixture = TestBed.createComponent(AvailabilityEditor);
    http = TestBed.inject(HttpTestingController);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    http.expectOne(URL).flush(week);
    await settle();
  }

  function select(id: string, value: string): void {
    const field = must(el.querySelector<HTMLSelectElement>(`#${id}`));
    field.value = value;
    field.dispatchEvent(new Event('change'));
  }

  function button(text: string): HTMLButtonElement {
    return must(Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim().startsWith(text)));
  }

  function must<T>(value: T | null | undefined): T {
    if (value === null || value === undefined) throw new Error('Element not found');
    return value;
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('shows the saved week in the member zone', async () => {
    await render();
    expect(must(el.querySelector<HTMLInputElement>('#availability-zone')).value).toBe('Europe/Madrid');
    expect(must(el.querySelector<HTMLSelectElement>('#window-day-0')).value).toBe('monday');
    expect(must(el.querySelector<HTMLSelectElement>('#window-start-0')).value).toBe('13:00');
    expect(must(el.querySelector<HTMLSelectElement>('#window-end-0')).value).toBe('15:00');
    expect(el.textContent).toContain('1 of 28 windows · 2 h a week');
  });

  it('adds the next day at the same times and saves the week sorted', async () => {
    await render();
    button('Add a window').click();
    await settle();
    expect(must(el.querySelector<HTMLSelectElement>('#window-day-1')).value).toBe('tuesday');
    select('window-day-1', 'saturday');
    select('window-start-1', '15:00');
    select('window-end-1', '18:00');
    button('Add a window').click();
    await settle();
    select('window-day-2', 'monday');
    select('window-start-2', '07:00');
    select('window-end-2', '08:30');
    await settle();

    button('Save week').click();
    const request = http.expectOne(URL);
    expect(request.request.method).toBe('PUT');
    expect(request.request.body).toEqual({
      timeZoneId: 'Europe/Madrid',
      windows: [
        { day: 'monday', start: '07:00', end: '08:30' },
        { day: 'monday', start: '13:00', end: '15:00' },
        { day: 'saturday', start: '15:00', end: '18:00' },
      ],
    });
    request.flush(request.request.body);
    await settle();
    expect(must(el.querySelector('#availability-status')).textContent).toContain('Saved 3 windows in Europe/Madrid.');
  });

  it('marks overlapping and backwards windows next to the row and sends nothing', async () => {
    await render();
    button('Add a window').click();
    await settle();
    select('window-day-1', 'monday');
    select('window-start-1', '14:00');
    select('window-end-1', '16:00');
    button('Add a window').click();
    await settle();
    select('window-start-2', '20:00');
    select('window-end-2', '19:00');
    await settle();

    button('Save week').click();
    await settle();

    expect(must(el.querySelector('#window-error-1')).textContent).toContain('Overlaps Monday 13:00–15:00.');
    expect(must(el.querySelector('#window-error-2')).textContent).toContain('24:00');
    expect(must(el.querySelector('#window-end-1')).getAttribute('aria-describedby')).toBe('window-error-1');
    http.expectNone(URL);
  });

  it('refuses a zone that is not in the list before saving and shows the API zone error', async () => {
    await render();
    const zone = must(el.querySelector<HTMLInputElement>('#availability-zone'));
    zone.value = 'Mars/Olympus';
    zone.dispatchEvent(new Event('input'));
    button('Save week').click();
    await settle();
    expect(el.textContent).toContain('Choose a time zone from the list');
    http.expectNone(URL);

    zone.value = 'America/Bogota';
    zone.dispatchEvent(new Event('input'));
    button('Save week').click();
    http.expectOne(URL).flush(
      { code: 'time_zone.invalid', message: 'Use an IANA time zone such as Europe/Madrid.' },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle();
    expect(el.textContent).toContain('Use an IANA time zone such as Europe/Madrid.');
  });

  it('lets the member clear the week', async () => {
    await render();
    button('Remove').click();
    await settle();
    expect(el.textContent).toContain('No windows yet');
    button('Save week').click();
    const request = http.expectOne(URL);
    expect(request.request.body).toEqual({ timeZoneId: 'Europe/Madrid', windows: [] });
    request.flush({ timeZoneId: 'Europe/Madrid', windows: [] });
    await settle();
    expect(must(el.querySelector('#availability-status')).textContent).toContain('no windows');
  });
});
