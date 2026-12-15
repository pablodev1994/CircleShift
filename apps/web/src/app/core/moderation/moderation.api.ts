import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

export const REPORT_REASONS = [
  'harassment',
  'hate_speech',
  'sexual_content',
  'contact_sharing',
  'paid_service',
  'spam',
  'minor_safety',
  'other',
] as const;
export const CASE_STATUSES = ['open', 'decided', 'appealed', 'closed'] as const;
export const DISPOSITIONS = ['no_action', 'warning', 'content_hidden'] as const;
export const NO_VIOLATION = 'no_violation';

export type ReportReason = (typeof REPORT_REASONS)[number];
export type CaseStatus = (typeof CASE_STATUSES)[number];
export type Disposition = (typeof DISPOSITIONS)[number];
export type TargetKind = 'post' | 'message' | 'profile';
export type AppealStatus = 'pending' | 'upheld' | 'overturned';

export interface CaseSummary {
  readonly id: string;
  readonly targetKind: TargetKind;
  readonly targetId: string;
  readonly subjectId: string;
  readonly subjectName: string;
  readonly status: CaseStatus;
  readonly reportCount: number;
  readonly suggestedLabels: readonly string[];
  readonly excerpt: string;
  readonly openedAt: string;
  readonly updatedAt: string;
  readonly disposition: Disposition | null;
}

export interface CasePage {
  readonly items: readonly CaseSummary[];
  readonly counts: Readonly<Record<CaseStatus, number>>;
  readonly limit: number;
  readonly offset: number;
}

/** A suggested label pointing at `evidence.slice(start, start + length)` (UTF-16 offsets). */
export interface Suggestion {
  readonly id: string;
  /** `rules-v1` for deterministic rules, otherwise the model version. */
  readonly source: string;
  readonly label: string;
  /** Null for rule matches. */
  readonly confidence: number | null;
  readonly start: number;
  readonly length: number;
}

export interface CaseReport {
  readonly id: string;
  readonly reporterId: string;
  readonly reporterName: string;
  readonly reason: ReportReason;
  readonly note: string | null;
  readonly policyVersion: string;
  readonly createdAt: string;
}

export interface Decision {
  readonly disposition: Disposition;
  readonly reason: string;
  readonly note: string | null;
  readonly decidedById: string;
  readonly decidedByName: string | null;
  readonly decidedAt: string;
  readonly policyVersion: string;
}

export interface Appeal {
  readonly id: string;
  readonly statement: string;
  readonly status: AppealStatus;
  readonly createdAt: string;
  readonly decidedById: string | null;
  readonly decidedByName: string | null;
  readonly decidedAt: string | null;
  readonly note: string | null;
}

export interface CaseDetail {
  readonly id: string;
  readonly targetKind: TargetKind;
  readonly targetId: string;
  readonly subjectId: string;
  readonly subjectName: string;
  readonly status: CaseStatus;
  /** Send back with a decision; a stale one gets 409 `moderation.stale_version`. */
  readonly version: number;
  readonly evidence: string;
  readonly policyVersion: string;
  readonly classifierStatus: 'ok' | 'unavailable' | 'off';
  readonly classifierModel: string | null;
  readonly openedAt: string;
  readonly reports: readonly CaseReport[];
  readonly suggestions: readonly Suggestion[];
  readonly decision: Decision | null;
  readonly appeal: Appeal | null;
  readonly canDecide: boolean;
  readonly canDecideAppeal: boolean;
}

/** A decision about the caller's own content; reporters and moderators stay private. */
export interface MemberDecision {
  readonly caseId: string;
  readonly targetKind: TargetKind;
  readonly targetId: string;
  readonly evidence: string;
  readonly status: CaseStatus;
  readonly disposition: Disposition;
  readonly reason: string;
  readonly note: string | null;
  readonly decidedAt: string;
  readonly policyVersion: string;
  readonly canAppeal: boolean;
  readonly appeal: {
    readonly statement: string;
    readonly status: AppealStatus;
    readonly createdAt: string;
    readonly decidedAt: string | null;
    readonly note: string | null;
  } | null;
}

@Injectable({ providedIn: 'root' })
export class ModerationApi {
  private readonly http = inject(HttpClient);

  /** 201 for a new report, 200 when the caller already reported it; both resolve. */
  report(targetKind: TargetKind, targetId: string, reason: ReportReason, note: string | null): Promise<{ id: string; created: boolean }> {
    return firstValueFrom(this.http.post<{ id: string; created: boolean }>('/api/v1/reports', { targetKind, targetId, reason, note }));
  }

  queue(status: CaseStatus, offset = 0, limit = 20): Promise<CasePage> {
    const params = new HttpParams().set('status', status).set('offset', offset).set('limit', limit);
    return firstValueFrom(this.http.get<CasePage>('/api/v1/moderation/cases', { params }));
  }

  get(caseId: string): Promise<CaseDetail> {
    return firstValueFrom(this.http.get<CaseDetail>(`/api/v1/moderation/cases/${encodeURIComponent(caseId)}`));
  }

  decide(caseId: string, disposition: Disposition, reason: string, note: string | null, version: number): Promise<CaseDetail> {
    return firstValueFrom(
      this.http.post<CaseDetail>(`/api/v1/moderation/cases/${encodeURIComponent(caseId)}/decision`, { disposition, reason, note, version }),
    );
  }

  decideAppeal(caseId: string, outcome: 'upheld' | 'overturned', note: string): Promise<CaseDetail> {
    return firstValueFrom(
      this.http.post<CaseDetail>(`/api/v1/moderation/cases/${encodeURIComponent(caseId)}/appeal/decision`, { outcome, note }),
    );
  }

  myDecisions(): Promise<readonly MemberDecision[]> {
    return firstValueFrom(this.http.get<readonly MemberDecision[]>('/api/v1/members/me/moderation-decisions'));
  }

  appeal(caseId: string, statement: string): Promise<MemberDecision> {
    return firstValueFrom(
      this.http.post<MemberDecision>(`/api/v1/members/me/moderation-decisions/${encodeURIComponent(caseId)}/appeal`, { statement }),
    );
  }
}
