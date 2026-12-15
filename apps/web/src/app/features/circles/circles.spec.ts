import { provideHttpClient } from '@angular/common/http';
import type { TestRequest } from '@angular/common/http/testing';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import type { Type } from '@angular/core';
import { provideRouter } from '@angular/router';

import { SessionService } from '../../core/auth/session.service';
import type { Circle, CircleEvent } from '../../core/circles/circles.api';
import { CircleDetail } from './circle-detail';
import { CircleEventPage } from './circle-event';
import { CircleList } from './circle-list';

const lastSeat: CircleEvent = {
  id: 'e1',
  circleId: 'c1',
  circleName: 'Spanish over coffee',
  title: 'Café chat',
  description: 'Bring a question.',
  startAt: '2026-12-20T18:00:00Z',
  endAt: '2026-12-20T19:00:00Z',
  minutes: 60,
  capacity: 5,
  reserved: 4,
  seatsLeft: 1,
  status: 'scheduled',
  version: 5,
  started: false,
  reservable: true,
  myReservation: false,
  isMember: true,
  isOrganizer: false,
};

const circle: Circle = {
  id: 'c1',
  name: 'Spanish over coffee',
  topic: 'languages',
  description: 'Practise Spanish together.',
  organizerId: 'o1',
  organizerName: 'Laura',
  memberCount: 3,
  myRole: null,
  nextEventAt: '2026-12-20T18:00:00Z',
  createdAt: '2026-12-01T10:00:00Z',
};

function must<T>(value: T | null | undefined): T {
  if (value === null || value === undefined) throw new Error('Expected a value.');
  return value;
}

function conflict(request: TestRequest, code: string, message: string): void {
  request.flush({ code, message }, { status: 409, statusText: 'Conflict' });
}

describe('circle pages', () => {
  let http: HttpTestingController;
  let el: HTMLElement;
  let fixture: ComponentFixture<unknown>;

  async function settle(): Promise<void> {
    for (let i = 0; i < 4; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  async function signIn(permissions: readonly string[]): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [CircleList, CircleDetail, CircleEventPage],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    const loading = TestBed.inject(SessionService).load();
    http.expectOne('/api/v1/auth/me').flush({ id: 'm1', displayName: 'Ana', roles: [], permissions });
    await loading;
  }

  function mount<T>(component: Type<T>, inputs: Record<string, unknown>): void {
    const created = TestBed.createComponent(component);
    for (const [name, value] of Object.entries(inputs)) created.componentRef.setInput(name, value);
    fixture = created;
    el = created.nativeElement as HTMLElement;
    document.body.appendChild(el);
    created.detectChanges();
  }

  function button(label: string): HTMLButtonElement {
    return must([...el.querySelectorAll<HTMLButtonElement>('button')].find((item) => item.textContent?.includes(label)));
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('reloads the event and says so when the last seat goes to someone else', async () => {
    await signIn([]);
    mount(CircleEventPage, { id: 'e1' });
    http.expectOne('/api/v1/circle-events/e1').flush(lastSeat);
    await settle();
    expect(el.textContent).toContain('1 of 5 seats left');

    button('Take a seat').click();
    const reserve = http.expectOne('/api/v1/circle-events/e1/reservation');
    expect(reserve.request.method).toBe('PUT');
    conflict(reserve, 'event.full', 'Every seat is taken.');
    await settle();
    http.expectOne('/api/v1/circle-events/e1').flush({ ...lastSeat, reserved: 5, seatsLeft: 0, reservable: false, version: 6 });
    await settle();

    expect(el.querySelector('[role="alert"]')?.textContent).toContain('last seat was just taken');
    expect(el.textContent).toContain('Full · 5 of 5 seats taken');
    expect(el.textContent).toContain('Every seat is taken.');
    expect([...el.querySelectorAll('button')].some((item) => item.textContent?.includes('Take a seat'))).toBeFalse();
  });

  it('takes and gives back a seat', async () => {
    await signIn([]);
    mount(CircleEventPage, { id: 'e1' });
    http.expectOne('/api/v1/circle-events/e1').flush(lastSeat);
    await settle();

    button('Take a seat').click();
    http.expectOne('/api/v1/circle-events/e1/reservation').flush({ ...lastSeat, reserved: 5, seatsLeft: 0, reservable: false, myReservation: true });
    await settle();
    expect(el.querySelector('#event-status')?.textContent).toContain('Your seat is reserved.');

    button('Give back my seat').click();
    const release = http.expectOne('/api/v1/circle-events/e1/reservation');
    expect(release.request.method).toBe('DELETE');
    release.flush(lastSeat);
    await settle();
    expect(el.querySelector('#event-status')?.textContent).toContain('given back');
  });

  it('lets the organizer cancel with the version on screen', async () => {
    await signIn(['circles.manage']);
    mount(CircleEventPage, { id: 'e1' });
    http.expectOne('/api/v1/circle-events/e1').flush({ ...lastSeat, isOrganizer: true });
    await settle();

    button('Cancel the event…').click();
    await settle();
    button('Cancel the event').click();
    const cancel = http.expectOne('/api/v1/circle-events/e1/cancel');
    expect(cancel.request.body).toEqual({ version: 5 });
    cancel.flush({ ...lastSeat, isOrganizer: true, status: 'cancelled', seatsLeft: 0, reservable: false, version: 6 });
    await settle();
    expect(el.textContent).toContain('The organizer cancelled this event.');
  });

  it('shows members only to members and joins', async () => {
    await signIn([]);
    mount(CircleDetail, { id: 'c1' });
    http.expectOne('/api/v1/circles/c1').flush(circle);
    await settle();
    http.expectOne((request) => request.url === '/api/v1/circles/c1/events').flush([lastSeat]);
    await settle();

    expect(el.textContent).toContain('Only members see who belongs');
    expect(el.textContent).toContain('1 of 5 seats left');
    expect(el.querySelector('#schedule-title')).toBeNull();

    button('Join this circle').click();
    http.expectOne('/api/v1/circles/c1/membership').flush({ ...circle, myRole: 'member', memberCount: 4 });
    await settle();
    http.expectOne('/api/v1/circles/c1/members').flush({
      members: [
        { memberId: 'o1', displayName: 'Laura', role: 'organizer', joinedAt: '2026-12-01T10:00:00Z' },
        { memberId: 'm1', displayName: 'Ana', role: 'member', joinedAt: '2026-12-15T10:00:00Z' },
      ],
      notListed: 2,
    });
    http.expectOne((request) => request.url === '/api/v1/circles/c1/events').flush([lastSeat]);
    await settle();

    expect(el.querySelector('#circle-status')?.textContent).toContain('You joined');
    expect(el.textContent).toContain('(organizer)');
    expect(el.textContent).toContain('2 more members keep their profiles out of view.');
  });

  it('checks a new event before sending it and maps API refusals to the field', async () => {
    await signIn(['circles.manage']);
    mount(CircleDetail, { id: 'c1' });
    http.expectOne('/api/v1/circles/c1').flush({ ...circle, myRole: 'organizer', organizerId: 'm1' });
    await settle();
    http.expectOne((request) => request.url === '/api/v1/circles/c1/events').flush([]);
    http.expectOne('/api/v1/circles/c1/members').flush({ members: [], notListed: 0 });
    await settle();

    const title = must(el.querySelector<HTMLInputElement>('#event-title'));
    title.value = 'Hi';
    title.dispatchEvent(new Event('input'));
    must(el.querySelector<HTMLFormElement>('#schedule-title + form')).dispatchEvent(new Event('submit'));
    await settle();
    expect(el.querySelector('#event-title-error')?.textContent).toContain('3 to 80');
    expect(el.querySelector('#event-start-error')?.textContent).toContain('Pick a date');
    expect(title.getAttribute('aria-invalid')).toBe('true');

    const start = new Date(Date.now() + 3 * 86_400_000);
    start.setMinutes(0, 0, 0);
    const pad = (value: number) => String(value).padStart(2, '0');
    const local = `${start.getFullYear()}-${pad(start.getMonth() + 1)}-${pad(start.getDate())}T${pad(start.getHours())}:00`;
    title.value = 'Café chat';
    title.dispatchEvent(new Event('input'));
    const when = must(el.querySelector<HTMLInputElement>('#event-start'));
    when.value = local;
    when.dispatchEvent(new Event('input'));
    must(el.querySelector<HTMLFormElement>('#schedule-title + form')).dispatchEvent(new Event('submit'));
    const schedule = http.expectOne('/api/v1/circles/c1/events');
    expect(schedule.request.body).toEqual({ title: 'Café chat', description: null, startAt: start.toISOString(), minutes: 60, capacity: 8 });
    schedule.flush({ code: 'event.capacity_invalid', message: 'An event has 2 to 50 seats.' }, { status: 422, statusText: 'Unprocessable' });
    await settle();
    expect(el.querySelector('#event-capacity-error')?.textContent).toContain('2 to 50');
  });

  it('offers the create form only with circles.manage', async () => {
    await signIn([]);
    mount(CircleList, { topic: 'languages', mine: undefined });
    const list = http.expectOne((request) => request.url === '/api/v1/circles');
    expect(list.request.params.get('topic')).toBe('languages');
    expect(list.request.params.has('mine')).toBeFalse();
    list.flush({ items: [circle], total: 1, limit: 20, offset: 0 });
    await settle();
    expect(el.textContent).toContain('Spanish over coffee');
    expect(el.textContent).toContain('Showing 1 of 1 circle.');
    expect([...el.querySelectorAll('button')].some((item) => item.textContent?.includes('Start a circle'))).toBeFalse();
  });
});
