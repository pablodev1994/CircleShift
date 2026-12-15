import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import type { ApiError } from '../../core/api/api-error';
import { toApiError } from '../../core/api/api-error';
import { formatInstant } from '../../core/exchanges/exchange-rules';
import type { CaseDetail, Disposition, Suggestion } from '../../core/moderation/moderation.api';
import { DISPOSITIONS, ModerationApi } from '../../core/moderation/moderation.api';
import {
  DISPOSITION_LABELS,
  NOTE_MAX_LENGTH,
  evidenceSegments,
  reasonLabel,
  reasonsFor,
  suggestionStrength,
} from '../../core/moderation/moderation-rules';

/**
 * One case: the reported content as it was when first reported, with
 * suggested spans highlighted, the reports, and the decision form. The
 * moderator picks the outcome and the rule; suggestions only point at text.
 * Appeals are decided here too, by a moderator other than the one who decided.
 */
@Component({
  selector: 'cs-moderation-case',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <p><a routerLink="/moderation">Back to the queue</a></p>
    <p class="status" role="status" id="case-status" tabindex="-1">{{ notice() }}</p>

    @if (loadError(); as message) {
      <div class="form-error" role="alert">
        <p>{{ message }}</p>
        <button type="button" class="button-secondary" (click)="load()">Try again</button>
      </div>
    } @else if (detail(); as item) {
      <article aria-labelledby="case-title">
        <h1 id="case-title">{{ kindLabel(item.targetKind) }} by {{ item.subjectName }}</h1>
        <dl class="facts">
          <dt>Status</dt>
          <dd data-testid="case-status">{{ item.status }}</dd>
          <dt>Opened</dt>
          <dd>{{ when(item.openedAt) }}</dd>
          <dt>Rules version</dt>
          <dd>{{ item.policyVersion }}</dd>
        </dl>

        <h2 id="evidence-title">Reported content</h2>
        <p class="field-hint">A cleaned copy from the time of the first report. Highlights mark suggested passages.</p>
        <p class="evidence" data-testid="evidence" aria-labelledby="evidence-title">
          @for (segment of segments(); track $index) {
            @if (segment.labels.length > 0) {
              <mark class="evidence-mark" [class.evidence-mark-active]="isActive(segment.suggestionIds)">{{ segment.text }}<span class="visually-hidden"> (suggested: {{ labels(segment.labels) }})</span></mark>
            } @else {
              <span>{{ segment.text }}</span>
            }
          }
        </p>

        <h2 id="suggestions-title">Suggestions <span class="ai-label">Automated</span></h2>
        @if (item.classifierStatus === 'unavailable') {
          <p class="notice">The suggestion model did not answer; only rule matches are shown.</p>
        }
        @if (item.suggestions.length === 0) {
          <p>No suggestions. Read the content and the reports.</p>
        } @else {
          <ul class="plain-list" aria-labelledby="suggestions-title">
            @for (suggestion of item.suggestions; track suggestion.id) {
              <li>
                <button type="button" class="link-button" (click)="active.set(suggestion.id)" [attr.aria-pressed]="active() === suggestion.id">
                  {{ reason(suggestion.label) }}
                </button>
                — “{{ excerpt(item.evidence, suggestion) }}” · {{ strength(suggestion) }} · {{ suggestion.source }}
              </li>
            }
          </ul>
        }

        <h2 id="reports-title">Reports ({{ item.reports.length }})</h2>
        <ul class="plain-list" aria-labelledby="reports-title">
          @for (report of item.reports; track report.id) {
            <li>
              <strong>{{ reason(report.reason) }}</strong> from {{ report.reporterName }} · {{ when(report.createdAt) }}
              @if (report.note) {
                <br /><span class="report-note">{{ report.note }}</span>
              }
            </li>
          }
        </ul>

        @if (item.decision; as decision) {
          <h2 id="decision-title">Decision</h2>
          <dl class="facts" aria-labelledby="decision-title">
            <dt>Outcome</dt>
            <dd data-testid="decision-outcome">{{ dispositionLabels[decision.disposition] }}</dd>
            <dt>Rule</dt>
            <dd>{{ reason(decision.reason) }}</dd>
            @if (decision.note) {
              <dt>Note</dt>
              <dd>{{ decision.note }}</dd>
            }
            <dt>By</dt>
            <dd>{{ decision.decidedByName }} · {{ when(decision.decidedAt) }} · {{ decision.policyVersion }}</dd>
          </dl>
        }

        @if (formError(); as problem) {
          <div class="form-error" role="alert" id="case-error" tabindex="-1">
            <p>{{ problem.message }}</p>
            @if (problem.code === 'moderation.stale_version' || problem.code === 'moderation.already_decided') {
              <button type="button" class="button-secondary" (click)="load()">Reload the case</button>
            }
          </div>
        }

        @if (item.canDecide) {
          <form class="decision-form" (submit)="$event.preventDefault(); decide(item)" novalidate>
            <h2 id="decide-title">Decide</h2>
            <fieldset class="field">
              <legend>Outcome</legend>
              @for (option of dispositionsFor(item); track option) {
                <label class="radio">
                  <input type="radio" name="disposition" [value]="option" [checked]="disposition() === option" (change)="choose(option)" />
                  <span>{{ dispositionLabels[option] }}</span>
                </label>
              }
            </fieldset>
            <div class="field">
              <label for="decision-reason">Rule</label>
              <select id="decision-reason" [value]="reasonCode()" (change)="reasonCode.set($any($event.target).value)">
                @for (code of reasonOptions(); track code) {
                  <option [value]="code" [selected]="code === reasonCode()">{{ reason(code) }}</option>
                }
              </select>
            </div>
            <div class="field">
              <label for="decision-note">Note to the member <span class="field-hint">(required for “something else”)</span></label>
              <textarea id="decision-note" rows="3" [maxLength]="noteMax" [value]="note()" (input)="note.set($any($event.target).value)"></textarea>
            </div>
            <button type="submit" class="button" [disabled]="busy()">Record decision</button>
          </form>
        } @else if (item.status === 'open') {
          <p class="notice">You reported this content, so another moderator decides it.</p>
        }

        @if (item.appeal; as appeal) {
          <h2 id="appeal-title">Appeal</h2>
          <p>{{ appeal.statement }}</p>
          <p class="field-hint">Filed {{ when(appeal.createdAt) }} · {{ appeal.status }}</p>
          @if (appeal.note) {
            <p>Answer from {{ appeal.decidedByName }}: {{ appeal.note }}</p>
          }
          @if (item.canDecideAppeal) {
            <div class="field">
              <label for="appeal-note">Answer to the member</label>
              <textarea id="appeal-note" rows="3" [maxLength]="noteMax" [value]="appealNote()" (input)="appealNote.set($any($event.target).value)"></textarea>
            </div>
            <div class="actions">
              <button type="button" class="button" [disabled]="busy()" (click)="decideAppeal(item, 'upheld')">Uphold decision</button>
              <button type="button" class="button-secondary" [disabled]="busy()" (click)="decideAppeal(item, 'overturned')">Overturn decision</button>
            </div>
          } @else if (appeal.status === 'pending') {
            <p class="notice">You made the original decision, so another moderator reviews this appeal.</p>
          }
        }
      </article>
    } @else {
      <p aria-live="polite">Loading case…</p>
    }
  `,
})
export class ModerationCase implements OnChanges {
  private readonly api = inject(ModerationApi);

  /** Route parameter (component input binding). */
  readonly id = input.required<string>();

  protected readonly detail = signal<CaseDetail | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly formError = signal<ApiError | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  protected readonly active = signal<string | null>(null);
  protected readonly disposition = signal<Disposition>('no_action');
  protected readonly reasonCode = signal('no_violation');
  protected readonly note = signal('');
  protected readonly appealNote = signal('');

  protected readonly segments = computed(() => {
    const item = this.detail();
    return item ? evidenceSegments(item.evidence, item.suggestions) : [];
  });
  protected readonly reasonOptions = computed(() => reasonsFor(this.disposition()));

  protected readonly dispositionLabels = DISPOSITION_LABELS;
  protected readonly noteMax = NOTE_MAX_LENGTH;
  protected readonly reason = reasonLabel;
  protected readonly strength = suggestionStrength;
  protected readonly when = (iso: string): string => formatInstant(iso);

  ngOnChanges(): void {
    void this.load();
  }

  protected kindLabel(kind: string): string {
    return kind === 'post' ? 'Post' : kind === 'message' ? 'Message' : 'Profile';
  }

  protected labels(codes: readonly string[]): string {
    return codes.map(reasonLabel).join(', ');
  }

  protected excerpt(evidence: string, suggestion: Suggestion): string {
    return evidence.slice(suggestion.start, suggestion.start + suggestion.length);
  }

  protected isActive(ids: readonly string[]): boolean {
    const active = this.active();
    return active !== null && ids.includes(active);
  }

  /** Only posts can be hidden for now. */
  protected dispositionsFor(item: CaseDetail): readonly Disposition[] {
    return DISPOSITIONS.filter((option) => option !== 'content_hidden' || item.targetKind === 'post');
  }

  protected choose(option: Disposition): void {
    this.disposition.set(option);
    const options = reasonsFor(option);
    if (!options.includes(this.reasonCode())) {
      // Start from the most frequent suggestion, if any; the moderator can change it.
      const suggested = this.detail()?.suggestions.find((suggestion) => options.includes(suggestion.label))?.label;
      this.reasonCode.set(suggested ?? options[0] ?? 'no_violation');
    }
  }

  protected async decide(item: CaseDetail): Promise<void> {
    await this.run(async () => {
      const updated = await this.api.decide(item.id, this.disposition(), this.reasonCode(), this.note().trim() || null, item.version);
      this.detail.set(updated);
      this.notice.set(`Decision recorded: ${DISPOSITION_LABELS[this.disposition()]}.`);
    });
  }

  protected async decideAppeal(item: CaseDetail, outcome: 'upheld' | 'overturned'): Promise<void> {
    await this.run(async () => {
      this.detail.set(await this.api.decideAppeal(item.id, outcome, this.appealNote().trim()));
      this.notice.set(outcome === 'upheld' ? 'Appeal answered: decision upheld.' : 'Appeal answered: decision overturned.');
    });
  }

  protected async load(): Promise<void> {
    this.loadError.set(null);
    this.formError.set(null);
    try {
      this.detail.set(await this.api.get(this.id()));
      this.disposition.set('no_action');
      this.reasonCode.set('no_violation');
    } catch (error) {
      const problem = toApiError(error);
      this.detail.set(null);
      this.loadError.set(problem.status === 404 ? 'This case does not exist or is about you.' : problem.message);
    }
  }

  private async run(action: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.formError.set(null);
    try {
      await action();
    } catch (error) {
      this.formError.set(toApiError(error));
    } finally {
      this.busy.set(false);
      void focusWhenPresent(this.formError() ? '#case-error' : '#case-status');
    }
  }
}
