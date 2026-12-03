import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { toApiError } from '../../core/api/api-error';
import { SessionService } from '../../core/auth/session.service';
import type { Exchange, ExchangePage, ExchangeRole } from '../../core/exchanges/exchanges.api';
import { EXCHANGE_ROLES, EXCHANGE_STATUSES, ExchangesApi } from '../../core/exchanges/exchanges.api';
import {
  ROLE_LABELS,
  STATUS_LABELS,
  counterpart,
  formatInstant,
  parseExchangeRole,
  parseExchangeStatus,
  providerLabel,
} from '../../core/exchanges/exchange-rules';
import { formatMinutes } from '../../core/posts/post-rules';

const PAGE_SIZE = 20;

/** Invitations the member received or sent; the role, status and page live in the URL. */
@Component({
  selector: 'cs-exchange-list',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="exchanges-title">
      <div class="board-heading">
        <h1 id="exchanges-title">Exchanges</h1>
        <div class="actions">
          <a routerLink="/availability">Weekly availability</a>
          <a routerLink="/board">Find an offer or request</a>
        </div>
      </div>

      <nav aria-label="Received or sent" class="actions status-filter">
        @for (option of roles; track option) {
          <a routerLink="/exchanges" [queryParams]="{ role: option }" [attr.aria-current]="currentRole() === option ? 'page' : null">
            {{ roleLabels[option] }}
          </a>
        }
      </nav>
      <nav aria-label="Filter by status" class="actions status-filter">
        <a routerLink="/exchanges" [queryParams]="{ role: currentRole() }" [attr.aria-current]="!statusFilter() ? 'page' : null">Any status</a>
        @for (option of statuses; track option) {
          <a
            routerLink="/exchanges"
            [queryParams]="{ role: currentRole(), status: option }"
            [attr.aria-current]="statusFilter() === option ? 'page' : null"
          >
            {{ statusLabels[option] }}
          </a>
        }
      </nav>

      @if (error(); as message) {
        <div class="form-error" role="alert">
          <p>{{ message }}</p>
          <button type="button" class="button-secondary" (click)="load()">Try again</button>
        </div>
      } @else if (page(); as result) {
        <p role="status">
          {{ result.total }} {{ roleLabels[currentRole()].toLowerCase() }} {{ result.total === 1 ? 'exchange' : 'exchanges' }}
          @if (statusFilter(); as current) {
            ({{ statusLabels[current].toLowerCase() }})
          }
        </p>
        @if (result.items.length === 0) {
          @if (currentRole() === 'received') {
            <p>
              Nobody has invited you yet. Members can only invite you from your published posts, and they get better slot
              suggestions once you <a routerLink="/availability">add your weekly availability</a>.
            </p>
          } @else {
            <p>You have not invited anyone yet. Pick an offer or request on <a routerLink="/board">the board</a>.</p>
          }
        }
        <ul class="plain-list">
          @for (exchange of result.items; track exchange.id) {
            <li class="post-card" [attr.data-exchange]="exchange.id">
              <p class="post-meta">
                <span class="exchange-status" [attr.data-status]="exchange.status">{{ statusLabels[exchange.status] }}</span>
                <span>{{ providerText(exchange) }}</span>
                <span>{{ minutes(exchange.sessionMinutes) }}</span>
              </p>
              <h2 class="post-title">
                <a [routerLink]="['/exchanges', exchange.id]">{{ exchange.post.title }}</a>
              </h2>
              <p class="field-hint">
                {{ currentRole() === 'received' ? 'From' : 'To' }} {{ other(exchange).displayName }}
                @if (exchange.status === 'proposed') {
                  · answer by {{ when(exchange.expiresAt) }}
                }
              </p>
            </li>
          }
        </ul>
        @if (result.total > result.limit) {
          <nav class="pager" aria-label="Pages">
            <button type="button" class="button-secondary" [disabled]="result.offset === 0" (click)="go(result.offset - result.limit)">
              Previous
            </button>
            <button
              type="button"
              class="button-secondary"
              [disabled]="result.offset + result.limit >= result.total"
              (click)="go(result.offset + result.limit)"
            >
              Next
            </button>
          </nav>
        }
      } @else {
        <p aria-live="polite">Loading exchanges…</p>
      }
    </section>
  `,
})
export class ExchangeList implements OnChanges {
  private readonly api = inject(ExchangesApi);
  private readonly router = inject(Router);
  private readonly session = inject(SessionService);

  // Query string (component input binding); the names match the API's.
  readonly role = input<string>();
  readonly status = input<string>();
  readonly offset = input<string>();

  protected readonly roles = EXCHANGE_ROLES;
  protected readonly statuses = EXCHANGE_STATUSES;
  protected readonly roleLabels = ROLE_LABELS;
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly minutes = formatMinutes;
  protected readonly when = (iso: string): string => formatInstant(iso);

  protected readonly currentRole = signal<ExchangeRole>('received');
  protected readonly statusFilter = signal<ReturnType<typeof parseExchangeStatus>>(undefined);
  protected readonly page = signal<ExchangePage | null>(null);
  protected readonly error = signal<string | null>(null);

  ngOnChanges(): void {
    this.currentRole.set(parseExchangeRole(this.role()));
    this.statusFilter.set(parseExchangeStatus(this.status()));
    void this.load();
  }

  protected other(exchange: Exchange) {
    return counterpart(exchange, this.session.me()?.id);
  }

  protected providerText(exchange: Exchange): string {
    return providerLabel(exchange, this.session.me()?.id);
  }

  protected go(offset: number): void {
    void this.router.navigate([], { queryParams: { offset: offset > 0 ? offset : null }, queryParamsHandling: 'merge' });
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    const offset = Number.parseInt(this.offset() ?? '0', 10);
    try {
      this.page.set(
        await this.api.list({
          role: this.currentRole(),
          status: this.statusFilter(),
          offset: Number.isFinite(offset) && offset > 0 ? offset : 0,
          limit: PAGE_SIZE,
        }),
      );
    } catch (error) {
      this.page.set(null);
      this.error.set(toApiError(error).message);
    }
  }
}
