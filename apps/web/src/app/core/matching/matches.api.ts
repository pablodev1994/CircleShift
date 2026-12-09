import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

import type { Post } from '../posts/posts.api';

export const MATCH_REASON_CODES = [
  'same_skill',
  'related_skill',
  'shared_keywords',
  'reciprocal_skill',
  'availability_overlap',
  'shared_language',
] as const;

export type MatchReasonCode = (typeof MATCH_REASON_CODES)[number];

/** One user-visible factor; only the list that belongs to its code is filled. */
export interface MatchReason {
  readonly code: MatchReasonCode | string;
  readonly skills: readonly string[];
  readonly keywords: readonly string[];
  readonly languages: readonly string[];
}

/** Each component and the weights are in [0, 1]. */
export interface MatchComponents {
  readonly compatibility: number;
  readonly reciprocal: number;
  readonly availability: number;
}

/** `embedding`: post texts compared by the embedding model (AI-assisted); `keyword`: shared words only. */
export type SimilaritySource = 'embedding' | 'keyword';

export const MATCH_VERDICTS = ['helpful', 'not_relevant'] as const;

export type MatchVerdict = (typeof MATCH_VERDICTS)[number];

/** Mirrors `MatchFeedbackReasons`; only for `not_relevant`. */
export const MATCH_FEEDBACK_REASONS = ['wrong_skill', 'wrong_level', 'times_dont_fit', 'already_in_touch', 'other'] as const;

export type MatchFeedbackReason = (typeof MATCH_FEEDBACK_REASONS)[number];

/** The caller's own verdict on one suggestion; nobody else sees it. */
export interface MatchFeedbackState {
  readonly verdict: MatchVerdict;
  readonly reason: MatchFeedbackReason | null;
}

export interface MatchFeedbackResult extends MatchFeedbackState {
  readonly postId: string;
  readonly candidatePostId: string;
  readonly modelVersion: string;
  readonly score: number;
  readonly rank: number;
  readonly updatedAt: string;
  readonly changed: boolean;
}

export interface Match {
  /** The other member's published post; invitations go to it. */
  readonly post: Post;
  readonly score: number;
  readonly components: MatchComponents;
  readonly reasons: readonly MatchReason[];
  readonly similaritySource: SimilaritySource | string;
  readonly feedback: MatchFeedbackState | null;
}

export interface MatchResults {
  /** The caller's own post the matches are for. */
  readonly post: Post;
  readonly modelVersion: string;
  /** The configured embedding model, used for items whose `similaritySource` is `embedding`. */
  readonly embeddingModel: string;
  readonly weights: MatchComponents;
  readonly disclaimer: string;
  /** Candidates that passed every hard filter (visibility, blocks, languages). */
  readonly eligible: number;
  readonly items: readonly Match[];
}

/** `GET /api/v1/matches`: ranked, explained matches for one of the caller's published posts. */
@Injectable({ providedIn: 'root' })
export class MatchesApi {
  private readonly http = inject(HttpClient);

  forPost(postId: string, limit?: number): Promise<MatchResults> {
    let params = new HttpParams().set('postId', postId);
    if (limit !== undefined) {
      params = params.set('limit', String(limit));
    }
    return firstValueFrom(this.http.get<MatchResults>('/api/v1/matches', { params }));
  }

  /** `PUT /api/v1/matches/{postId}/feedback/{candidatePostId}`: replaces the caller's verdict. */
  setFeedback(postId: string, candidatePostId: string, feedback: MatchFeedbackState): Promise<MatchFeedbackResult> {
    return firstValueFrom(
      this.http.put<MatchFeedbackResult>(`/api/v1/matches/${encodeURIComponent(postId)}/feedback/${encodeURIComponent(candidatePostId)}`, {
        verdict: feedback.verdict,
        reason: feedback.reason,
      }),
    );
  }

  /** `DELETE …/feedback/{candidatePostId}`: withdraws the verdict; harmless when there is none. */
  async removeFeedback(postId: string, candidatePostId: string): Promise<void> {
    await firstValueFrom(
      this.http.delete(`/api/v1/matches/${encodeURIComponent(postId)}/feedback/${encodeURIComponent(candidatePostId)}`),
    );
  }
}
