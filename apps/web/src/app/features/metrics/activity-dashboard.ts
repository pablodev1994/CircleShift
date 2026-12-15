import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { Router } from '@angular/router';

import { toApiError } from '../../core/api/api-error';
import { WEEK_CHOICES, WEEK_METRICS, barPercent, formatCount, formatRate, formatWeek, parseWeeks, summarize } from '../../core/metrics/metric-rules';
import type { CommunityReport, WeekFigures } from '../../core/metrics/metrics.api';
import { MetricsApi } from '../../core/metrics/metrics.api';

/**
 * Community activity for coordinators and admins: weekly counts and 4-week
 * retention from `GET /api/v1/metrics/community`. Every figure is an
 * aggregate; small counts arrive withheld and are shown as such, never as 0.
 * The number of weeks is in the URL (`?weeks=`).
 */
@Component({
  selector: 'cs-activity-dashboard',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="activity-title">
      <h1 id="activity-title">Community activity</h1>
      <p class="field-hint">
        Counts per UTC week (Monday to Sunday). No names or member ids: counts of 1 to {{ minimumGroup() - 1 }} are withheld,
        together with every figure worked out from them.
      </p>

      <form class="search" aria-label="Choose the period" (submit)="$event.preventDefault(); apply()">
        <div class="field">
          <label for="activity-weeks">Weeks</label>
          <select id="activity-weeks" (change)="weeksChoice.set(+$any($event.target).value)">
            @for (option of choices(); track option) {
              <option [value]="option" [selected]="option === weeksChoice()">Last {{ option }} weeks</option>
            }
          </select>
        </div>
        <button type="submit" class="button">Show</button>
      </form>

      @if (error(); as message) {
        <div class="form-error" role="alert">
          <p>{{ message }}</p>
          <button type="button" class="button-secondary" (click)="reload()">Try again</button>
        </div>
      } @else if (report(); as data) {
        <p role="status">
          {{ data.weeks.length }} weeks · policy {{ data.policy }}
          @if (summary().withheldCells > 0) {
            · {{ summary().withheldCells }} withheld {{ summary().withheldCells === 1 ? 'figure' : 'figures' }}
          }
        </p>

        <section aria-labelledby="headline-title">
          <h2 id="headline-title">Last complete week</h2>
          @if (summary().week; as week) {
            <dl class="facts">
              <dt>Week of</dt>
              <dd>{{ weekLabel(week.weekStart) }}</dd>
              <dt>Active members</dt>
              <dd>{{ count(week.activeMembers) }}</dd>
              <dt>Sessions completed</dt>
              <dd>{{ count(week.sessionsCompleted) }}</dd>
              <dt>Seat fill</dt>
              <dd>{{ rate(week.fillRate, week.eventsHeld === 0 ? 'No events' : 'Withheld') }}</dd>
            </dl>
          } @else {
            <p>No complete week in this period yet.</p>
          }
          @if (summary().cohort; as cohort) {
            <p>
              Of the members who first took part in the week of {{ weekLabel(cohort.weekStart) }},
              {{ cohort.returned === null ? 'a withheld number' : count(cohort.returned) }}
              ({{ rate(cohort.rate, 'withheld') }}) came back within 4 weeks.
            </p>
          }
        </section>

        <section aria-labelledby="weekly-title">
          <h2 id="weekly-title">Week by week</h2>
          <div class="table-scroll" role="region" aria-labelledby="weekly-title" tabindex="0">
            <table class="score-table activity-table">
              <caption class="visually-hidden">Weekly community figures, oldest week first</caption>
              <thead>
                <tr>
                  <th scope="col">Week of</th>
                  @for (metric of metrics; track metric.key) {
                    <th scope="col">{{ metric.label }}</th>
                  }
                </tr>
              </thead>
              <tbody>
                @for (week of data.weeks; track week.weekStart) {
                  <tr>
                    <th scope="row">
                      {{ weekLabel(week.weekStart) }}
                      @if (!week.complete) {
                        <span class="field-hint">(so far)</span>
                      }
                    </th>
                    @for (metric of metrics; track metric.key) {
                      <td>{{ cell(week, metric.key) }}</td>
                    }
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </section>

        <section aria-labelledby="active-chart-title">
          <h2 id="active-chart-title">Active members per week</h2>
          <ul class="plain-list bar-list">
            @for (week of data.weeks; track week.weekStart) {
              <li>
                <span class="bar-label">{{ weekLabel(week.weekStart) }}</span>
                <span class="bar-track" aria-hidden="true"><span class="bar" [style.width.%]="activeBar(week)"></span></span>
                <span class="bar-value">{{ count(week.activeMembers) }}</span>
              </li>
            }
          </ul>
        </section>

        <section aria-labelledby="retention-title">
          <h2 id="retention-title">Retention</h2>
          <p class="field-hint">A cohort is everyone whose first activity was in that week; they count as back when active again in the 4 weeks after it.</p>
          <div class="table-scroll" role="region" aria-labelledby="retention-title" tabindex="0">
            <table class="score-table">
              <thead>
                <tr>
                  <th scope="col">First week</th>
                  <th scope="col">Members</th>
                  <th scope="col">Came back</th>
                  <th scope="col">Rate</th>
                </tr>
              </thead>
              <tbody>
                @for (cohort of data.retention; track cohort.weekStart) {
                  <tr>
                    <th scope="row">{{ weekLabel(cohort.weekStart) }}</th>
                    <td>{{ count(cohort.members) }}</td>
                    @if (cohort.settled) {
                      <td>{{ cohort.members === null ? '—' : count(cohort.returned) }}</td>
                      <td>{{ cohort.members === null ? '—' : rate(cohort.rate, 'Withheld') }}</td>
                    } @else {
                      <td colspan="2">Follow-up weeks not over</td>
                    }
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </section>

        <section aria-labelledby="definitions-title">
          <h2 id="definitions-title">What the figures mean</h2>
          <dl class="facts">
            @for (metric of metrics; track metric.key) {
              <dt>{{ metric.label }}</dt>
              <dd>{{ metric.definition }}</dd>
            }
          </dl>
        </section>
      } @else {
        <p aria-live="polite">Loading activity…</p>
      }
    </section>
  `,
})
export class ActivityDashboard implements OnChanges {
  private readonly api = inject(MetricsApi);
  private readonly router = inject(Router);

  /** Query parameter, bound by the router. */
  readonly weeks = input<string>();

  protected readonly report = signal<CommunityReport | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly weeksChoice = signal(8);
  protected readonly summary = computed(() => {
    const report = this.report();
    return report ? summarize(report) : { week: null, cohort: null, withheldCells: 0 };
  });
  protected readonly minimumGroup = computed(() => this.report()?.minimumGroupSize ?? 5);

  protected readonly metrics = WEEK_METRICS;
  protected readonly count = formatCount;
  protected readonly rate = formatRate;
  protected readonly weekLabel = formatWeek;

  /** The menu always includes the period in the URL, even when it is not a preset. */
  protected readonly choices = computed(() => [...new Set([...WEEK_CHOICES, this.weeksChoice()])].sort((a, b) => a - b));

  private loaded = 8;

  ngOnChanges(): void {
    this.loaded = parseWeeks(this.weeks());
    this.weeksChoice.set(this.loaded);
    void this.load();
  }

  protected apply(): void {
    void this.router.navigate([], { queryParams: { weeks: this.weeksChoice() } });
  }

  protected reload(): void {
    void this.load();
  }

  protected cell(week: WeekFigures, key: keyof WeekFigures): string {
    if (key === 'fillRate') return formatRate(week.fillRate, week.eventsHeld === 0 ? '—' : 'Withheld');
    const value = week[key];
    return typeof value === 'number' || value === null ? formatCount(value) : String(value);
  }

  protected activeBar(week: WeekFigures): number {
    return barPercent(week.activeMembers, this.report()?.weeks.map((item) => item.activeMembers) ?? []);
  }

  private async load(): Promise<void> {
    this.report.set(null);
    this.error.set(null);
    try {
      this.report.set(await this.api.community(this.loaded));
    } catch (error) {
      this.error.set(toApiError(error).message);
    }
  }
}
