import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import { SessionService } from '../../core/auth/session.service';
import type { EventField } from '../../core/circles/circle-rules';
import { CIRCLE_LIMITS, EVENT_DURATIONS, checkEventDraft, seatSummary } from '../../core/circles/circle-rules';
import type { Circle, CircleEvent, Roster } from '../../core/circles/circles.api';
import { CirclesApi } from '../../core/circles/circles.api';
import { formatInstant } from '../../core/exchanges/exchange-rules';
import { CATEGORY_LABELS } from '../../core/posts/post-rules';

/**
 * One circle: what it is about, joining and leaving, the member list (members
 * only), its events with seat counts, and — for its organizer — a form to
 * schedule an event. Times show in the reader's time zone and are sent as UTC.
 */
@Component({
  selector: 'cs-circle-detail',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (notFound()) {
      <section aria-labelledby="circle-missing">
        <h1 id="circle-missing">Circle not found</h1>
        <p>This circle does not exist or is not available to you. <a routerLink="/circles">Back to circles</a>.</p>
      </section>
    } @else if (circle(); as item) {
      <article aria-labelledby="circle-title">
        <p><a routerLink="/circles">← All circles</a></p>
        <h1 id="circle-title">{{ item.name }}</h1>
        <p class="post-meta">
          {{ categoryLabels[item.topic] }} · {{ item.memberCount }} {{ item.memberCount === 1 ? 'member' : 'members' }}
          @if (item.organizerName) {
            · organized by {{ item.organizerName }}
          }
        </p>
        @if (item.description) {
          <p class="post-body">{{ item.description }}</p>
        }
        <p class="status" role="status" id="circle-status" tabindex="-1">{{ notice() }}</p>
        @if (error(); as message) {
          <div class="form-error" role="alert" id="circle-error" tabindex="-1"><p>{{ message }}</p></div>
        }

        <div class="actions">
          @if (item.myRole === null) {
            <button type="button" class="button" [disabled]="busy()" (click)="join()">Join this circle</button>
          } @else if (item.myRole === 'member') {
            @if (confirmLeave()) {
              <p id="leave-warning">Leaving gives back your seats at events that have not started.</p>
              <button type="button" class="button-danger" [disabled]="busy()" (click)="leave()" aria-describedby="leave-warning">
                Leave the circle
              </button>
              <button type="button" class="button-secondary" (click)="confirmLeave.set(false)">Stay</button>
            } @else {
              <button type="button" class="button-secondary" (click)="confirmLeave.set(true)">Leave…</button>
            }
          } @else {
            <p>You organize this circle.</p>
          }
        </div>

        <section aria-labelledby="events-title">
          <h2 id="events-title">{{ showPast() ? 'Past events' : 'Upcoming events' }}</h2>
          <button type="button" class="link-button" (click)="togglePast()">
            {{ showPast() ? 'Show upcoming events' : 'Show past events' }}
          </button>
          @if (events(); as list) {
            @if (list.length === 0) {
              <p>{{ showPast() ? 'No past events.' : 'No event planned yet.' }}</p>
            } @else {
              <ul class="plain-list posts">
                @for (event of list; track event.id) {
                  <li>
                    <article class="post-card" [attr.aria-labelledby]="'event-' + event.id">
                      <h3 class="post-title" [id]="'event-' + event.id">
                        <a [routerLink]="['/circles/events', event.id]">{{ event.title }}</a>
                      </h3>
                      <p class="post-meta">{{ when(event.startAt) }} · {{ event.minutes }} min</p>
                      <p class="post-meta">
                        {{ seats(event) }}
                        @if (event.myReservation) {
                          · you have a seat
                        }
                      </p>
                    </article>
                  </li>
                }
              </ul>
            }
          } @else {
            <p aria-live="polite">Loading events…</p>
          }
        </section>

        @if (canSchedule()) {
          <section aria-labelledby="schedule-title">
            <h2 id="schedule-title">Schedule an event</h2>
            <form (submit)="$event.preventDefault(); schedule()" novalidate>
              @if (scheduleError(); as message) {
                <div class="form-error" role="alert" id="schedule-error" tabindex="-1"><p>{{ message }}</p></div>
              }
              <div class="field">
                <label for="event-title">Title</label>
                <input
                  id="event-title"
                  [maxLength]="limits.titleMax"
                  [value]="title()"
                  (input)="title.set(value($event))"
                  [attr.aria-invalid]="problems().title ? 'true' : null"
                  [attr.aria-describedby]="problems().title ? 'event-title-error' : null"
                />
                @if (problems().title; as message) {
                  <p class="field-error" id="event-title-error">{{ message }}</p>
                }
              </div>
              <div class="field">
                <label for="event-start">Starts ({{ zone }})</label>
                <input
                  id="event-start"
                  type="datetime-local"
                  step="900"
                  [value]="startLocal()"
                  (input)="startLocal.set(value($event))"
                  [attr.aria-invalid]="problems().startLocal ? 'true' : null"
                  [attr.aria-describedby]="problems().startLocal ? 'event-start-error' : 'event-start-hint'"
                />
                <p class="field-hint" id="event-start-hint">On a quarter hour, 1 hour to {{ limits.leadDays }} days ahead.</p>
                @if (problems().startLocal; as message) {
                  <p class="field-error" id="event-start-error">{{ message }}</p>
                }
              </div>
              <div class="field">
                <label for="event-minutes">Length</label>
                <select id="event-minutes" (change)="minutes.set(+value($event))">
                  @for (option of durations; track option) {
                    <option [value]="option" [selected]="option === minutes()">{{ option }} minutes</option>
                  }
                </select>
              </div>
              <div class="field">
                <label for="event-capacity">Seats</label>
                <input
                  id="event-capacity"
                  type="text"
                  inputmode="numeric"
                  [value]="capacityText()"
                  (input)="capacityText.set(value($event))"
                  [attr.aria-invalid]="problems().capacity ? 'true' : null"
                  [attr.aria-describedby]="problems().capacity ? 'event-capacity-error' : 'event-capacity-hint'"
                />
                <p class="field-hint" id="event-capacity-hint">{{ limits.capacityMin }} to {{ limits.capacityMax }}, you included if you take one.</p>
                @if (problems().capacity; as message) {
                  <p class="field-error" id="event-capacity-error">{{ message }}</p>
                }
              </div>
              <div class="field">
                <label for="event-description">Details</label>
                <textarea
                  id="event-description"
                  rows="3"
                  [maxLength]="limits.descriptionMax"
                  [value]="details()"
                  (input)="details.set(value($event))"
                  [attr.aria-invalid]="problems().description ? 'true' : null"
                  [attr.aria-describedby]="problems().description ? 'event-description-error' : null"
                ></textarea>
                @if (problems().description; as message) {
                  <p class="field-error" id="event-description-error">{{ message }}</p>
                }
              </div>
              <button type="submit" class="button" [disabled]="busy()">Schedule the event</button>
            </form>
          </section>
        }

        <section aria-labelledby="roster-title">
          <h2 id="roster-title">Members</h2>
          @if (item.myRole === null) {
            <p>Only members see who belongs to the circle.</p>
          } @else if (roster(); as list) {
            <ul class="plain-list">
              @for (entry of list.members; track entry.memberId) {
                <li>
                  <a [routerLink]="['/members', entry.memberId]">{{ entry.displayName }}</a>
                  @if (entry.role === 'organizer') {
                    (organizer)
                  }
                </li>
              }
            </ul>
            @if (list.notListed > 0) {
              <p class="field-hint">
                {{ list.notListed }} more {{ list.notListed === 1 ? 'member keeps their profile' : 'members keep their profiles' }} out of view.
              </p>
            }
          } @else {
            <p aria-live="polite">Loading members…</p>
          }
        </section>
      </article>
    } @else if (error(); as message) {
      <div class="form-error" role="alert"><p>{{ message }}</p></div>
    } @else {
      <p aria-live="polite">Loading circle…</p>
    }
  `,
})
export class CircleDetail implements OnChanges {
  private readonly api = inject(CirclesApi);
  private readonly router = inject(Router);
  private readonly session = inject(SessionService);

  readonly id = input.required<string>();

  protected readonly circle = signal<Circle | null>(null);
  protected readonly events = signal<readonly CircleEvent[] | null>(null);
  protected readonly roster = signal<Roster | null>(null);
  protected readonly notFound = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  protected readonly confirmLeave = signal(false);
  protected readonly showPast = signal(false);

  protected readonly title = signal('');
  protected readonly startLocal = signal('');
  protected readonly minutes = signal(60);
  protected readonly capacityText = signal('8');
  protected readonly details = signal('');
  protected readonly problems = signal<Partial<Record<EventField, string>>>({});
  protected readonly scheduleError = signal<string | null>(null);

  protected readonly canSchedule = computed(
    () => this.circle()?.myRole === 'organizer' && (this.session.me()?.permissions.includes('circles.manage') ?? false),
  );
  protected readonly categoryLabels = CATEGORY_LABELS;
  protected readonly limits = CIRCLE_LIMITS;
  protected readonly durations = EVENT_DURATIONS;
  protected readonly seats = seatSummary;
  protected readonly zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  protected readonly when = (iso: string): string => formatInstant(iso);

  ngOnChanges(): void {
    this.circle.set(null);
    this.notFound.set(false);
    this.showPast.set(false);
    void this.load();
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement).value;
  }

  protected togglePast(): void {
    this.showPast.update((past) => !past);
    void this.loadEvents();
  }

  protected async join(): Promise<void> {
    await this.act(async () => {
      this.circle.set(await this.api.join(this.id()));
      this.notice.set('You joined the circle.');
      await Promise.all([this.loadRoster(), this.loadEvents()]);
    });
  }

  protected async leave(): Promise<void> {
    await this.act(async () => {
      await this.api.leave(this.id());
      this.confirmLeave.set(false);
      this.circle.set(await this.api.get(this.id()));
      this.roster.set(null);
      this.notice.set('You left the circle. Your seats at upcoming events were given back.');
      await this.loadEvents();
    });
  }

  protected async schedule(): Promise<void> {
    const capacity = /^\d{1,3}$/.test(this.capacityText().trim()) ? Number(this.capacityText().trim()) : Number.NaN;
    const checked = checkEventDraft(
      { title: this.title(), description: this.details(), startLocal: this.startLocal(), minutes: this.minutes(), capacity },
      new Date(),
    );
    this.problems.set(checked.problems);
    if (!checked.startAt) {
      this.scheduleError.set('Check the highlighted fields.');
      void focusWhenPresent('#schedule-error');
      return;
    }

    this.busy.set(true);
    this.scheduleError.set(null);
    try {
      const details = this.details().trim();
      const created = await this.api.schedule(this.id(), {
        title: this.title().trim(),
        description: details === '' ? null : details,
        startAt: checked.startAt,
        minutes: this.minutes(),
        capacity,
      });
      await this.router.navigate(['/circles/events', created.id]);
    } catch (error) {
      const failure = toApiError(error);
      const field: EventField | null =
        failure.code === 'event.title_invalid' ? 'title'
        : failure.code === 'event.start_invalid' ? 'startLocal'
        : failure.code === 'event.capacity_invalid' ? 'capacity'
        : failure.code === 'event.description_invalid' ? 'description'
        : null;
      if (field) this.problems.set({ [field]: failure.message });
      this.scheduleError.set(failure.message);
      void focusWhenPresent('#schedule-error');
    } finally {
      this.busy.set(false);
    }
  }

  private async act(work: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await work();
      void focusWhenPresent('#circle-status');
    } catch (error) {
      this.error.set(toApiError(error).message);
      void focusWhenPresent('#circle-error');
    } finally {
      this.busy.set(false);
    }
  }

  private async load(): Promise<void> {
    this.error.set(null);
    try {
      const circle = await this.api.get(this.id());
      this.circle.set(circle);
      await Promise.all([this.loadEvents(), circle.myRole ? this.loadRoster() : Promise.resolve()]);
    } catch (error) {
      const failure = toApiError(error);
      if (failure.status === 404) {
        this.notFound.set(true);
      } else {
        this.error.set(failure.message);
      }
    }
  }

  private async loadEvents(): Promise<void> {
    this.events.set(null);
    try {
      this.events.set(await this.api.events(this.id(), this.showPast() ? 'past' : 'upcoming'));
    } catch (error) {
      this.events.set([]);
      this.error.set(toApiError(error).message);
    }
  }

  private async loadRoster(): Promise<void> {
    try {
      this.roster.set(await this.api.roster(this.id()));
    } catch (error) {
      this.error.set(toApiError(error).message);
    }
  }
}
