import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

export const POST_KINDS = ['offer', 'request'] as const;
/** `hidden`: a moderator hid the post; only its author still sees it. */
export const POST_STATUSES = ['draft', 'published', 'archived', 'hidden'] as const;
export const SKILL_CATEGORIES = ['languages', 'technology', 'creative', 'home', 'career', 'wellbeing'] as const;

export type PostKind = (typeof POST_KINDS)[number];
export type PostStatus = (typeof POST_STATUSES)[number];
export type SkillCategory = (typeof SKILL_CATEGORIES)[number];

/** An entry in the canonical skill catalog (`GET /api/v1/skills`). */
export interface Skill {
  readonly id: string;
  readonly slug: string;
  readonly name: string;
  readonly category: SkillCategory;
}

export interface Post {
  readonly id: string;
  readonly kind: PostKind;
  readonly status: PostStatus;
  readonly title: string;
  readonly body: string;
  readonly sessionMinutes: number;
  /** Send this back on every change; a stale one gets 409 `post.stale_version`. */
  readonly version: number;
  readonly author: { readonly id: string; readonly displayName: string };
  readonly skill: Skill;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly publishedAt: string | null;
  readonly archivedAt: string | null;
}

export interface FeedPage {
  readonly items: readonly Post[];
  readonly limit: number;
  /** Pass back as `cursor` for the next page; `null` on the last page. */
  readonly nextCursor: string | null;
}

export interface OwnPostsPage {
  readonly items: readonly Post[];
  readonly total: number;
  readonly limit: number;
  readonly offset: number;
}

export interface FeedSearch {
  readonly kind?: PostKind;
  readonly category?: SkillCategory;
  readonly skill?: string;
  readonly q?: string;
  readonly cursor?: string;
  readonly limit?: number;
}

export interface PostContent {
  readonly kind: PostKind;
  /** Catalog slug, e.g. `bike-repair`. */
  readonly skill: string;
  readonly title: string;
  readonly body: string | null;
  readonly sessionMinutes: number;
}

function params(values: object): HttpParams {
  let result = new HttpParams();
  for (const [key, value] of Object.entries(values)) {
    if (value !== undefined && value !== null && value !== '') {
      result = result.set(key, String(value));
    }
  }
  return result;
}

/** `/api/v1/skills` and `/api/v1/posts`: the catalog, the board and the caller's own posts. */
@Injectable({ providedIn: 'root' })
export class PostsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/posts';
  private skillsRequest: Promise<readonly Skill[]> | null = null;

  /** The catalog changes rarely, so one request per page load is enough. */
  skills(): Promise<readonly Skill[]> {
    this.skillsRequest ??= firstValueFrom(this.http.get<readonly Skill[]>('/api/v1/skills')).catch((error: unknown) => {
      this.skillsRequest = null;
      throw error;
    });
    return this.skillsRequest;
  }

  search(search: FeedSearch): Promise<FeedPage> {
    return firstValueFrom(this.http.get<FeedPage>(this.base, { params: params(search) }));
  }

  mine(status?: PostStatus, offset = 0, limit = 20): Promise<OwnPostsPage> {
    return firstValueFrom(this.http.get<OwnPostsPage>(`${this.base}/mine`, { params: params({ status, offset, limit }) }));
  }

  get(postId: string): Promise<Post> {
    return firstValueFrom(this.http.get<Post>(`${this.base}/${encodeURIComponent(postId)}`));
  }

  create(content: PostContent, publish: boolean): Promise<Post> {
    return firstValueFrom(this.http.post<Post>(this.base, { ...content, publish }));
  }

  edit(postId: string, version: number, content: PostContent): Promise<Post> {
    return firstValueFrom(this.http.put<Post>(`${this.base}/${encodeURIComponent(postId)}`, { ...content, version }));
  }

  publish(postId: string, version: number): Promise<Post> {
    return firstValueFrom(this.http.post<Post>(`${this.base}/${encodeURIComponent(postId)}/publish`, { version }));
  }

  archive(postId: string, version: number): Promise<Post> {
    return firstValueFrom(this.http.post<Post>(`${this.base}/${encodeURIComponent(postId)}/archive`, { version }));
  }
}
