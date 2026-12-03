import type { OnInit } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import type { AvailabilityWindow, Weekday } from '../../core/exchanges/exchanges.api';
import { ExchangesApi, WEEKDAYS } from '../../core/exchanges/exchanges.api';
import {
  EXCHANGE_LIMITS,
  WEEKDAY_LABELS,
  sortWeek,
  timeOptions,
  totalMinutes,
  weekProblems,
} from '../../core/exchanges/exchange-rules';
import { browserTimeZone, timeZoneOptions } from '../../core/profile/profile-rules';

const WINDOW_CODES = new Set(['availability.time_invalid', 'availability.window_empty', 'availability.overlap', 'availability.day_invalid']);

/**
 * The member's weekly availability, in their own wall-clock time and zone.
 * The whole week is saved at once (the API replaces it in one transaction).
 * Other members never see it; they only see slots where both weeks overlap.
 */
@Component({
  selector: 'cs-availability-editor',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="availability-title" class="form-page">
      <h1 id="availability-title">Weekly availability</h1>
      <p>
        Add the times you can usually hold a session, on your own clock. Nobody sees this list; when someone invites you,
        CircleShift suggests slots where both of your weeks overlap and shows each of you your own local time.
      </p>

      @if (loadError(); as message) {
        <div class="form-error" role="alert">
          <p>{{ message }}</p>
          <button type="button" class="button-secondary" (click)="load()">Try again</button>
        </div>
      } @else if (!loaded()) {
        <p aria-live="polite">Loading your week…</p>
      } @else {
        <form (submit)="$event.preventDefault(); save()" novalidate>
          <div class="field">
            <label for="availability-zone">Time zone</label>
            <input
              id="availability-zone"
              list="availability-zone-options"
              autocomplete="off"
              [value]="zone()"
              (input)="zone.set(value($event))"
              [attr.aria-invalid]="zoneProblem() ? true : null"
              aria-describedby="availability-zone-hint"
            />
            <datalist id="availability-zone-options">
              @for (option of zones; track option) {
                <option [value]="option"></option>
              }
            </datalist>
            <p class="field-hint" id="availability-zone-hint">
              An IANA zone such as Europe/Madrid. When it changes its clocks, your windows stay at the same local time and
              move by an hour for members in other zones.
              @if (zone() !== browserZone) {
                <button type="button" class="link-button" (click)="zone.set(browserZone)">Use this device's zone ({{ browserZone }})</button>
              }
            </p>
            @if (zoneProblem(); as message) {
              <p class="field-error" role="alert">{{ message }}</p>
            }
          </div>

          <fieldset class="week">
            <legend>Windows</legend>
            @if (windows().length === 0) {
              <p>No windows yet, so nobody can get slot suggestions with you.</p>
            }
            <ul class="plain-list week-list">
              @for (window of windows(); track $index; let i = $index) {
                <li class="week-row" [attr.data-window]="i">
                  <div class="field">
                    <label [for]="'window-day-' + i">Day</label>
                    <select [id]="'window-day-' + i" (change)="update(i, 'day', value($event))" [attr.aria-describedby]="problemFor(i) ? 'window-error-' + i : null">
                      @for (day of weekdays; track day) {
                        <option [value]="day" [selected]="day === window.day">{{ dayLabels[day] }}</option>
                      }
                    </select>
                  </div>
                  <div class="field">
                    <label [for]="'window-start-' + i">From</label>
                    <select [id]="'window-start-' + i" (change)="update(i, 'start', value($event))" [attr.aria-describedby]="problemFor(i) ? 'window-error-' + i : null">
                      @for (time of starts; track time) {
                        <option [value]="time" [selected]="time === window.start">{{ time }}</option>
                      }
                    </select>
                  </div>
                  <div class="field">
                    <label [for]="'window-end-' + i">To</label>
                    <select
                      [id]="'window-end-' + i"
                      (change)="update(i, 'end', value($event))"
                      [attr.aria-invalid]="problemFor(i) ? true : null"
                      [attr.aria-describedby]="problemFor(i) ? 'window-error-' + i : null"
                    >
                      @for (time of ends; track time) {
                        <option [value]="time" [selected]="time === window.end">{{ time }}</option>
                      }
                    </select>
                  </div>
                  <button type="button" class="button-secondary" (click)="remove(i)">
                    Remove<span class="visually-hidden"> {{ dayLabels[window.day] }} {{ window.start }}–{{ window.end }}</span>
                  </button>
                  @if (problemFor(i); as message) {
                    <p class="field-error week-error" [id]="'window-error-' + i">{{ message }}</p>
                  }
                </li>
              }
            </ul>
            <button type="button" class="button-secondary" [disabled]="windows().length >= limits.windowsMax" (click)="add()">
              Add a window
            </button>
            <p class="field-hint">
              {{ windows().length }} of {{ limits.windowsMax }} windows · {{ hours() }} a week. Times use 15-minute steps; end a
              late evening at 24:00. Windows on the same day may touch but not overlap.
            </p>
          </fieldset>

          @if (weekProblem(); as message) {
            <p class="form-error" role="alert">{{ message }}</p>
          }
          @if (saveError(); as message) {
            <p class="form-error" role="alert">{{ message }}</p>
          }
          <div class="actions">
            <button type="submit" class="button" [disabled]="saving()">{{ saving() ? 'Saving…' : 'Save week' }}</button>
            <a routerLink="/exchanges">Your exchanges</a>
          </div>
          <p class="status" role="status" id="availability-status" tabindex="-1">{{ notice() }}</p>
        </form>
      }
    </section>
  `,
})
export class AvailabilityEditor implements OnInit {
  private readonly api = inject(ExchangesApi);

  protected readonly zones = timeZoneOptions();
  protected readonly browserZone = browserTimeZone();
  protected readonly weekdays = WEEKDAYS;
  protected readonly dayLabels = WEEKDAY_LABELS;
  protected readonly starts = timeOptions('start');
  protected readonly ends = timeOptions('end');
  protected readonly limits = EXCHANGE_LIMITS;

  protected readonly loaded = signal(false);
  protected readonly loadError = signal<string | null>(null);
  protected readonly zone = signal('');
  protected readonly windows = signal<AvailabilityWindow[]>([]);
  protected readonly saving = signal(false);
  protected readonly notice = signal('');
  protected readonly saveError = signal<string | null>(null);
  /** Shown only after a save attempt, so a half-edited row does not shout. */
  protected readonly submitted = signal(false);
  private readonly serverZoneError = signal<string | null>(null);

  protected readonly problems = computed(() => weekProblems(this.windows()));
  protected readonly weekProblem = computed(() =>
    this.submitted() ? (this.problems().find((problem) => problem.index === null)?.message ?? null) : null,
  );
  protected readonly zoneProblem = computed(() => {
    if (this.serverZoneError()) return this.serverZoneError();
    if (!this.submitted()) return null;
    const zone = this.zone().trim();
    if (zone === '') return 'Choose your time zone.';
    return this.zones.includes(zone) ? null : 'Choose a time zone from the list, such as Europe/Madrid.';
  });
  protected readonly hours = computed(() => {
    const minutes = totalMinutes(this.windows());
    const hours = Math.floor(minutes / 60);
    const rest = minutes % 60;
    return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`;
  });

  ngOnInit(): void {
    void this.load();
  }

  protected problemFor(index: number): string | null {
    if (!this.submitted()) return null;
    return this.problems().find((problem) => problem.index === index)?.message ?? null;
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement | HTMLSelectElement).value;
  }

  protected update(index: number, field: 'day' | 'start' | 'end', value: string): void {
    this.windows.update((list) =>
      list.map((window, i) => (i === index ? { ...window, [field]: field === 'day' ? (value as Weekday) : value } : window)),
    );
    this.notice.set('');
  }

  /** A new window starts on the day after the last one, at the same times. */
  protected add(): void {
    const list = this.windows();
    const last = list.at(-1);
    const day: Weekday = (last && WEEKDAYS[(WEEKDAYS.indexOf(last.day) + 1) % WEEKDAYS.length]) ?? 'monday';
    this.windows.set([...list, { day, start: last?.start ?? '18:00', end: last?.end ?? '20:00' }]);
    void focusWhenPresent(`#window-day-${list.length}`);
  }

  protected remove(index: number): void {
    this.windows.update((list) => list.filter((_, i) => i !== index));
    this.notice.set('Window removed. Save the week to keep the change.');
    const next = Math.min(index, this.windows().length - 1);
    void focusWhenPresent(next >= 0 ? `#window-day-${next}` : '#availability-zone');
  }

  protected async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const week = await this.api.availability();
      this.zone.set(week.timeZoneId);
      this.windows.set([...week.windows]);
      this.loaded.set(true);
    } catch (error) {
      this.loadError.set(toApiError(error).message);
    }
  }

  protected async save(): Promise<void> {
    this.submitted.set(true);
    this.serverZoneError.set(null);
    this.saveError.set(null);
    if (this.zoneProblem() || this.problems().length > 0) {
      void focusWhenPresent('[aria-invalid="true"], .form-error');
      return;
    }

    this.saving.set(true);
    try {
      const saved = await this.api.saveAvailability({
        timeZoneId: this.zone().trim(),
        windows: sortWeek(this.windows()),
      });
      this.zone.set(saved.timeZoneId);
      this.windows.set([...saved.windows]);
      this.submitted.set(false);
      this.notice.set(
        saved.windows.length === 0
          ? `Saved. You have no windows in ${saved.timeZoneId}.`
          : `Saved ${saved.windows.length} ${saved.windows.length === 1 ? 'window' : 'windows'} in ${saved.timeZoneId}.`,
      );
      void focusWhenPresent('#availability-status');
    } catch (error) {
      const problem = toApiError(error);
      if (problem.code === 'time_zone.invalid') {
        this.serverZoneError.set(problem.message);
        void focusWhenPresent('#availability-zone');
      } else {
        this.saveError.set(
          WINDOW_CODES.has(problem.code) || problem.code === 'availability.too_many_windows'
            ? `${problem.message} Check the windows and save again.`
            : problem.message,
        );
        void focusWhenPresent('.form-error');
      }
    } finally {
      this.saving.set(false);
    }
  }
}
