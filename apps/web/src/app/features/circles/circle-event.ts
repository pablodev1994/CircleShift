import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import { SessionService } from '../../core/auth/session.service';
import { eventConflictMessage, reservationBlocker, seatSummary } from '../../core/circles/circle-rules';
import type { CircleEvent as EventView } from '../../core/circles/circles.api';
import { CirclesApi } from '../../core/circles/circles.api';
import { formatInstant } from '../../core/exchanges/exchange-rules';

/**
 * A circle event: time in the reader's zone and in UTC, a seat meter, and
 * taking or giving back a seat. When the last seat goes to someone else
 * (409 `event.full`) or the event changed, the page reloads the event and
 * says why, so the counts on screen are never older than the refusal. The
 * organizer can cancel with the version they are looking at.
 */
@Component({
  selector: 'cs-circle-event',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (notFound()) {
      <section aria-labelledby="event-missing">
        <h1 id="event-missing">Event not found</h1>
        <p>This event does not exist or is not available to you. <a routerLink="/circles">Back to circles</a>.</p>
      </section>
    } @else if (event(); as item) {
      <article aria-labelledby="event-title">
        <p><a [routerLink]="['/circles', item.circleId]">← {{ item.circleName }}</a></p>
        <h1 id="event-title">{{ item.title }}</h1>
        @if (item.status === 'cancelled') {
          <p class="notice" role="note">The organizer cancelled this event.</p>
        }
        <dl class="facts">
          <dt>Starts</dt>
          <dd>{{ when(item.startAt) }}</dd>
          <dt>In UTC</dt>
          <dd>{{ utc(item.startAt) }}</dd>
          <dt>Length</dt>
          <dd>{{ item.minutes }} minutes</dd>
          <dt>Seats</dt>
          <dd>
            <span id="event-seats">{{ seats(item) }}</span>
            @if (item.status === 'scheduled') {
              <meter
                class="seat-meter"
                min="0"
                [max]="item.capacity"
                [value]="item.reserved"
                [attr.high]="item.capacity - 1"
                aria-labelledby="event-seats"
              ></meter>
            }
          </dd>
        </dl>
        @if (item.description) {
          <p class="post-body">{{ item.description }}</p>
        }

        <p class="status" role="status" id="event-status" tabindex="-1">{{ notice() }}</p>
        @if (error(); as message) {
          <div class="form-error" role="alert" id="event-error" tabindex="-1"><p>{{ message }}</p></div>
        }

        <div class="actions">
          @if (item.myReservation) {
            <p>You have a seat.</p>
            @if (!item.started && item.status === 'scheduled') {
              <button type="button" class="button-secondary" [disabled]="busy()" (click)="release()">Give back my seat</button>
            }
          } @else if (item.reservable) {
            <button type="button" class="button" [disabled]="busy()" (click)="reserve()">Take a seat</button>
          } @else if (blocker(); as reason) {
            <p>{{ reason }}</p>
            @if (!item.isMember && item.status === 'scheduled' && !item.started) {
              <a [routerLink]="['/circles', item.circleId]">Go to the circle to join</a>
            }
          }
        </div>

        @if (canCancel()) {
          <section aria-labelledby="cancel-title">
            <h2 id="cancel-title">Cancel the event</h2>
            @if (confirmCancel()) {
              <p id="cancel-warning">Everyone holding a seat loses it. This cannot be undone.</p>
              <div class="actions">
                <button type="button" class="button-danger" [disabled]="busy()" (click)="cancel()" aria-describedby="cancel-warning">
                  Cancel the event
                </button>
                <button type="button" class="button-secondary" (click)="confirmCancel.set(false)">Keep it</button>
              </div>
            } @else {
              <button type="button" class="button-secondary" (click)="confirmCancel.set(true)">Cancel the event…</button>
            }
          </section>
        }
      </article>
    } @else if (error(); as message) {
      <div class="form-error" role="alert"><p>{{ message }}</p></div>
    } @else {
      <p aria-live="polite">Loading event…</p>
    }
  `,
})
export class CircleEventPage implements OnChanges {
  private readonly api = inject(CirclesApi);
  private readonly session = inject(SessionService);

  readonly id = input.required<string>();

  protected readonly event = signal<EventView | null>(null);
  protected readonly notFound = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  protected readonly confirmCancel = signal(false);

  protected readonly blocker = computed(() => {
    const event = this.event();
    return event ? reservationBlocker(event) : null;
  });
  protected readonly canCancel = computed(() => {
    const event = this.event();
    return (
      !!event &&
      event.isOrganizer &&
      event.status === 'scheduled' &&
      !event.started &&
      (this.session.me()?.permissions.includes('circles.manage') ?? false)
    );
  });
  protected readonly seats = seatSummary;
  protected readonly when = (iso: string): string => formatInstant(iso);
  protected readonly utc = (iso: string): string => formatInstant(iso, 'UTC');

  ngOnChanges(): void {
    this.event.set(null);
    this.notFound.set(false);
    void this.load();
  }

  protected reserve(): Promise<void> {
    return this.act(() => this.api.reserve(this.id()), 'Your seat is reserved.');
  }

  protected release(): Promise<void> {
    return this.act(() => this.api.release(this.id()), 'Your seat was given back.');
  }

  protected cancel(): Promise<void> {
    const version = this.event()?.version ?? 0;
    return this.act(() => this.api.cancel(this.id(), version), 'The event is cancelled.');
  }

  private async act(work: () => Promise<EventView>, done: string): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    this.notice.set('');
    try {
      this.event.set(await work());
      this.confirmCancel.set(false);
      this.notice.set(done);
      void focusWhenPresent('#event-status');
    } catch (error) {
      const failure = toApiError(error);
      this.error.set(eventConflictMessage(failure.code, failure.message));
      this.confirmCancel.set(false);
      if (failure.status === 409) {
        await this.load();
      }
      void focusWhenPresent('#event-error');
    } finally {
      this.busy.set(false);
    }
  }

  private async load(): Promise<void> {
    try {
      this.event.set(await this.api.event(this.id()));
    } catch (error) {
      const failure = toApiError(error);
      if (failure.status === 404) {
        this.notFound.set(true);
      } else {
        this.error.set(failure.message);
      }
    }
  }
}
