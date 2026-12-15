import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { toApiError } from '../../core/api/api-error';
import { formatInstant } from '../../core/exchanges/exchange-rules';
import type { CasePage, CaseStatus } from '../../core/moderation/moderation.api';
import { CASE_STATUSES, ModerationApi } from '../../core/moderation/moderation.api';
import { DISPOSITION_LABELS, reasonLabel } from '../../core/moderation/moderation-rules';

const PAGE_SIZE = 20;

const STATUS_LABELS: Readonly<Record<CaseStatus, string>> = {
  open: 'Waiting for review',
  decided: 'Decided',
  appealed: 'Appealed',
  closed: 'Closed',
};

/**
 * The moderator queue. Open cases come oldest first; each card shows what
 * was reported, how often, and which labels were suggested. Suggestions are
 * hints only — nothing changes until a moderator decides. Status and page
 * live in the URL.
 */
@Component({
  selector: 'cs-moderation-queue',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="queue-title">
      <h1 id="queue-title">Moderation</h1>
      <p class="field-hint">
        Reports wait here for a person to decide. Suggested labels come from fixed rules and an automated model; they never
        hide content or warn anyone by themselves.
      </p>

      <nav aria-label="Filter by status" class="actions status-filter">
        @for (option of statuses; track option) {
          <a
            [routerLink]="[]"
            [queryParams]="{ status: option === 'open' ? null : option, offset: null }"
            [attr.aria-current]="option === current() ? 'page' : null"
          >
            {{ statusLabels[option] }} ({{ page()?.counts?.[option] ?? 0 }})
          </a>
        }
      </nav>

      @if (error(); as message) {
        <div class="form-error" role="alert">
          <p>{{ message }}</p>
          <button type="button" class="button-secondary" (click)="load()">Try again</button>
        </div>
      }

      @if (page(); as result) {
        @if (result.items.length === 0) {
          <p>Nothing here.</p>
        } @else {
          <ul class="plain-list moderation-cases" aria-labelledby="queue-title">
            @for (item of result.items; track item.id) {
              <li>
                <article class="moderation-card" [attr.aria-labelledby]="'case-' + item.id">
                  <h2 class="post-title" [id]="'case-' + item.id">
                    <a [routerLink]="['/moderation/cases', item.id]">{{ kindLabel(item.targetKind) }} by {{ item.subjectName }}</a>
                  </h2>
                  <p class="post-meta">
                    <span>{{ item.reportCount }} {{ item.reportCount === 1 ? 'report' : 'reports' }}</span>
                    <span>opened {{ when(item.openedAt) }}</span>
                    @if (item.disposition) {
                      <span>{{ dispositionLabels[item.disposition] }}</span>
                    }
                  </p>
                  <p class="evidence evidence-excerpt">{{ item.excerpt }}</p>
                  @if (item.suggestedLabels.length > 0) {
                    <p class="field-hint">
                      <span class="ai-label">Suggested</span>
                      {{ labels(item.suggestedLabels) }}
                    </p>
                  }
                </article>
              </li>
            }
          </ul>
          @if (result.offset > 0 || result.items.length === result.limit) {
            <nav class="pager" aria-label="Pages">
              <button type="button" class="button-secondary" [disabled]="result.offset === 0" (click)="go(result.offset - result.limit)">
                Previous
              </button>
              <button
                type="button"
                class="button-secondary"
                [disabled]="result.offset + result.limit >= result.counts[current()]"
                (click)="go(result.offset + result.limit)"
              >
                Next
              </button>
            </nav>
          }
        }
      } @else if (!error()) {
        <p aria-live="polite">Loading cases…</p>
      }
    </section>
  `,
})
export class ModerationQueue implements OnChanges {
  private readonly api = inject(ModerationApi);
  private readonly router = inject(Router);

  /** Query string (component input binding). */
  readonly status = input<string>();
  readonly offset = input<string>();

  protected readonly statuses = CASE_STATUSES;
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly dispositionLabels = DISPOSITION_LABELS;
  protected readonly when = (iso: string): string => formatInstant(iso);
  protected readonly current = signal<CaseStatus>('open');
  protected readonly page = signal<CasePage | null>(null);
  protected readonly error = signal<string | null>(null);

  ngOnChanges(): void {
    const wanted = CASE_STATUSES.find((status) => status === this.status());
    this.current.set(wanted ?? 'open');
    void this.load();
  }

  protected kindLabel(kind: string): string {
    return kind === 'post' ? 'Post' : kind === 'message' ? 'Message' : 'Profile';
  }

  protected labels(codes: readonly string[]): string {
    return codes.map(reasonLabel).join(' · ');
  }

  protected go(offset: number): void {
    void this.router.navigate([], { queryParams: { offset: offset > 0 ? offset : null }, queryParamsHandling: 'merge' });
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    const offset = Number.parseInt(this.offset() ?? '0', 10);
    try {
      this.page.set(await this.api.queue(this.current(), Number.isFinite(offset) && offset > 0 ? offset : 0, PAGE_SIZE));
    } catch (error) {
      this.page.set(null);
      this.error.set(toApiError(error).message);
    }
  }
}
