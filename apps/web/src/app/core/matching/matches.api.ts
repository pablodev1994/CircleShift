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

export interface Match {
  /** The other member's published post; invitations go to it. */
  readonly post: Post;
  readonly score: number;
  readonly components: MatchComponents;
  readonly reasons: readonly MatchReason[];
}

export interface MatchResults {
  /** The caller's own post the matches are for. */
  readonly post: Post;
  readonly modelVersion: string;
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
}
