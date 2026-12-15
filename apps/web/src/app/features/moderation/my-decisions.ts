import type { OnInit } from '@angular/core';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import { formatInstant } from '../../core/exchanges/exchange-rules';
import type { MemberDecision } from '../../core/moderation/moderation.api';
import { ModerationApi } from '../../core/moderation/moderation.api';
import { APPEAL_MAX_LENGTH, APPEAL_MIN_LENGTH, DISPOSITION_LABELS, reasonLabel } from '../../core/moderation/moderation-rules';

/**
 * Moderation decisions about the member's own posts, messages or profile,
 * with the rule and the moderator's note. Each decision that took action can
 * be appealed once; another moderator answers.
 */
@Component({
  selector: 'cs-my-decisions',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="decisions-title">
      <h1 id="decisions-title">Moderation decisions about you</h1>
      <p class="field-hint">You are told every outcome and the rule behind it. Who reported you is never shown.</p>
      <p class="status" role="status" id="decisions-status" tabindex="-1">{{ notice() }}</p>

      @if (error(); as message) {
        <div class="form-error" role="alert" id="decisions-error" tabindex="-1">
          <p>{{ message }}</p>
        </div>
      }

      @if (decisions(); as items) {
        @if (items.length === 0) {
          <p>No decisions about you.</p>
        } @else {
          <ul class="plain-list">
            @for (item of items; track item.caseId) {
              <li>
                <article class="moderation-card" [attr.aria-labelledby]="'decision-' + item.caseId">
                  <h2 class="post-title" [id]="'decision-' + item.caseId">
                    {{ dispositionLabels[item.disposition] }} · your {{ item.targetKind }}
                  </h2>
                  <p class="evidence evidence-excerpt">{{ item.evidence }}</p>
                  <dl class="facts">
                    <dt>Rule</dt>
                    <dd>{{ reason(item.reason) }}</dd>
                    @if (item.note) {
                      <dt>Moderator's note</dt>
                      <dd>{{ item.note }}</dd>
                    }
                    <dt>Decided</dt>
                    <dd>{{ when(item.decidedAt) }} · {{ item.policyVersion }}</dd>
                    @if (item.appeal; as appeal) {
                      <dt>Your appeal</dt>
                      <dd>
                        {{ appealStatus(appeal.status) }}
                        @if (appeal.note) {
                          — {{ appeal.note }}
                        }
                      </dd>
                    }
                  </dl>
                  @if (item.canAppeal) {
                    @if (appealing() === item.caseId) {
                      <form (submit)="$event.preventDefault(); appeal(item)" novalidate>
                        <div class="field">
                          <label [for]="'appeal-' + item.caseId">Why should this be looked at again?</label>
                          <textarea
                            [id]="'appeal-' + item.caseId"
                            rows="4"
                            [maxLength]="maxLength"
                            [value]="statement()"
                            (input)="statement.set($any($event.target).value)"
                            [attr.aria-describedby]="'appeal-hint-' + item.caseId"
                          ></textarea>
                          <p class="field-hint" [id]="'appeal-hint-' + item.caseId">
                            {{ minLength }}–{{ maxLength }} characters. You can appeal each decision once.
                          </p>
                        </div>
                        <div class="actions">
                          <button type="submit" class="button" [disabled]="busy()">Send appeal</button>
                          <button type="button" class="button-secondary" (click)="appealing.set(null)">Cancel</button>
                        </div>
                      </form>
                    } @else {
                      <button type="button" class="button-secondary" (click)="startAppeal(item.caseId)">Appeal this decision</button>
                    }
                  }
                </article>
              </li>
            }
          </ul>
        }
      } @else if (!error()) {
        <p aria-live="polite">Loading…</p>
      }
    </section>
  `,
})
export class MyDecisions implements OnInit {
  private readonly api = inject(ModerationApi);

  protected readonly decisions = signal<readonly MemberDecision[] | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  protected readonly appealing = signal<string | null>(null);
  protected readonly statement = signal('');

  protected readonly dispositionLabels = DISPOSITION_LABELS;
  protected readonly reason = reasonLabel;
  protected readonly minLength = APPEAL_MIN_LENGTH;
  protected readonly maxLength = APPEAL_MAX_LENGTH;
  protected readonly when = (iso: string): string => formatInstant(iso);

  ngOnInit(): void {
    void this.load();
  }

  protected appealStatus(status: string): string {
    return status === 'pending' ? 'Waiting for another moderator' : status === 'upheld' ? 'Decision upheld' : 'Decision overturned';
  }

  protected startAppeal(caseId: string): void {
    this.statement.set('');
    this.appealing.set(caseId);
    void focusWhenPresent(`#appeal-${caseId}`);
  }

  protected async appeal(item: MemberDecision): Promise<void> {
    const text = this.statement().trim();
    if (text.length < APPEAL_MIN_LENGTH) {
      this.error.set(`Explain your appeal in at least ${APPEAL_MIN_LENGTH} characters.`);
      void focusWhenPresent('#decisions-error');
      return;
    }

    this.busy.set(true);
    this.error.set(null);
    try {
      const updated = await this.api.appeal(item.caseId, text);
      this.decisions.update((items) => items?.map((candidate) => (candidate.caseId === updated.caseId ? updated : candidate)) ?? null);
      this.appealing.set(null);
      this.notice.set('Appeal sent. Another moderator will review it.');
      void focusWhenPresent('#decisions-status');
    } catch (error) {
      this.error.set(toApiError(error).message);
      void focusWhenPresent('#decisions-error');
    } finally {
      this.busy.set(false);
    }
  }

  private async load(): Promise<void> {
    try {
      this.decisions.set(await this.api.myDecisions());
    } catch (error) {
      this.error.set(toApiError(error).message);
    }
  }
}
