import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import type { ReportReason, TargetKind } from '../../core/moderation/moderation.api';
import { ModerationApi, REPORT_REASONS } from '../../core/moderation/moderation.api';
import { REASON_LABELS, REPORT_NOTE_MAX_LENGTH } from '../../core/moderation/moderation-rules';

/**
 * "Report" for a post, message or profile: pick a reason, optionally add a
 * note, send. Moderators see the report; the reported member never learns who
 * sent it. Reporting twice just confirms the first report.
 */
@Component({
  selector: 'cs-report-button',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (sent()) {
      <p class="field-hint" role="status">{{ sent() }}</p>
    } @else if (open()) {
      <form class="report-form" (submit)="$event.preventDefault(); send()" novalidate [attr.aria-labelledby]="prefix() + '-title'">
        <p class="report-title" [id]="prefix() + '-title'"><strong>Report this {{ targetKind() }}</strong></p>
        <div class="field">
          <label [for]="prefix() + '-reason'">Reason</label>
          <select [id]="prefix() + '-reason'" (change)="reason.set($any($event.target).value)">
            @for (code of reasons; track code) {
              <option [value]="code" [selected]="code === reason()">{{ labels[code] }}</option>
            }
          </select>
        </div>
        <div class="field">
          <label [for]="prefix() + '-note'">
            Details <span class="field-hint">({{ reason() === 'other' ? 'required' : 'optional' }})</span>
          </label>
          <textarea [id]="prefix() + '-note'" rows="2" [maxLength]="noteMax" [value]="note()" (input)="note.set($any($event.target).value)"></textarea>
        </div>
        @if (error(); as message) {
          <p class="form-error" role="alert">{{ message }}</p>
        }
        <div class="actions">
          <button type="submit" class="button" [disabled]="busy()">Send report</button>
          <button type="button" class="button-secondary" (click)="open.set(false)">Cancel</button>
        </div>
      </form>
    } @else {
      <button type="button" class="link-button report-button" (click)="start()">Report</button>
    }
  `,
})
export class ReportButton {
  private readonly api = inject(ModerationApi);

  readonly targetKind = input.required<TargetKind>();
  readonly targetId = input.required<string>();

  protected readonly reasons = REPORT_REASONS;
  protected readonly labels = REASON_LABELS;
  protected readonly noteMax = REPORT_NOTE_MAX_LENGTH;
  protected readonly open = signal(false);
  protected readonly busy = signal(false);
  protected readonly reason = signal<ReportReason>('spam');
  protected readonly note = signal('');
  protected readonly error = signal<string | null>(null);
  protected readonly sent = signal<string | null>(null);

  protected prefix(): string {
    return `report-${this.targetId()}`;
  }

  protected start(): void {
    this.open.set(true);
    void focusWhenPresent(`#${this.prefix()}-reason`);
  }

  protected async send(): Promise<void> {
    const note = this.note().trim();
    if (this.reason() === 'other' && note === '') {
      this.error.set('Tell moderators what is wrong when you pick “Something else”.');
      return;
    }

    this.busy.set(true);
    this.error.set(null);
    try {
      const result = await this.api.report(this.targetKind(), this.targetId(), this.reason(), note || null);
      this.sent.set(result.created ? 'Thanks — a moderator will review it.' : 'You already reported this; moderators have it.');
    } catch (error) {
      this.error.set(toApiError(error).message);
    } finally {
      this.busy.set(false);
    }
  }
}
