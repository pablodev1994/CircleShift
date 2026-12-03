import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import { SessionService } from '../../core/auth/session.service';
import type { Post, PostKind, Skill, SkillCategory } from '../../core/posts/posts.api';
import { PostsApi, SKILL_CATEGORIES } from '../../core/posts/posts.api';
import {
  CATEGORY_LABELS,
  POST_LIMITS,
  parseCategory,
  parseKind,
  parseSearchText,
  parseSkillSlug,
} from '../../core/posts/post-rules';
import { PostCard } from './post-card';

const PAGE_SIZE = 20;

/**
 * The offers & requests board. The filters are Signals bound to the inputs;
 * "Search" copies them into the URL, and the URL drives what is loaded, so
 * results can be shared and survive reloads. "Show more" follows the API's
 * cursor and appends.
 */
@Component({
  selector: 'cs-post-board',
  imports: [PostCard, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="board-title">
      <div class="board-heading">
        <h1 id="board-title">Offers &amp; requests</h1>
        @if (session.signedIn()) {
          <div class="actions">
            <a class="button" routerLink="/board/new">New post</a>
            <a routerLink="/board/mine">Your posts</a>
          </div>
        }
      </div>
      @if (!session.signedIn()) {
        <p class="notice" role="note">
          You are seeing posts by members with public profiles. <a routerLink="/sign-in">Sign in</a> to see more and post your own.
        </p>
      }

      <form class="search" role="search" aria-label="Filter posts" (submit)="$event.preventDefault(); search()">
        <div class="field">
          <label for="board-kind">Type</label>
          <select id="board-kind" [value]="kindFilter()" (change)="kindFilter.set(value($event))">
            <option value="">Offers and requests</option>
            <option value="offer">Offers</option>
            <option value="request">Requests</option>
          </select>
        </div>
        <div class="field">
          <label for="board-category">Category</label>
          <select id="board-category" [value]="categoryFilter()" (change)="pickCategory(value($event))">
            <option value="">Any category</option>
            @for (option of categories; track option) {
              <option [value]="option">{{ categoryLabels[option] }}</option>
            }
          </select>
        </div>
        <div class="field">
          <label for="board-skill">Skill</label>
          <select id="board-skill" [value]="skillFilter()" (change)="skillFilter.set(value($event))" [disabled]="skills().length === 0">
            <option value="">Any skill</option>
            @for (option of skillOptions(); track option.slug) {
              <option [value]="option.slug" [selected]="option.slug === skillFilter()">{{ option.name }}</option>
            }
          </select>
        </div>
        <div class="field">
          <label for="board-q">Words</label>
          <input
            id="board-q"
            type="search"
            [maxLength]="limits.searchMax"
            [value]="textFilter()"
            (input)="textFilter.set(value($event))"
          />
        </div>
        <button class="button" type="submit">Search</button>
        @if (filtered()) {
          <button class="button-secondary" type="button" (click)="clear()">Clear filters</button>
        }
      </form>

      @if (error(); as message) {
        <div class="form-error" role="alert">
          <p>{{ message }}</p>
          <button type="button" class="button-secondary" (click)="reload()">Try again</button>
        </div>
      } @else if (loading() && posts().length === 0) {
        <p aria-live="polite">Loading posts…</p>
      } @else {
        <p id="board-status" role="status" tabindex="-1">
          @if (posts().length === 0) {
            No posts match these filters yet.
          } @else {
            Showing {{ posts().length }} {{ posts().length === 1 ? 'post' : 'posts' }}@if (nextCursor()) {, more available}.
          }
        </p>
        @if (posts().length === 0 && session.signedIn()) {
          <p>Know something others could learn? <a routerLink="/board/new">Post an offer</a>.</p>
        }
        <ul class="plain-list posts">
          @for (post of posts(); track post.id) {
            <li><cs-post-card [post]="post" /></li>
          }
        </ul>
        @if (nextCursor()) {
          <button type="button" class="button-secondary" [disabled]="loading()" (click)="more()">
            {{ loading() ? 'Loading…' : 'Show more' }}
          </button>
        }
      }
    </section>
  `,
})
export class PostBoard implements OnChanges {
  private readonly api = inject(PostsApi);
  private readonly router = inject(Router);
  protected readonly session = inject(SessionService);

  // Query string (component input binding).
  readonly kind = input<string>();
  readonly category = input<string>();
  readonly skill = input<string>();
  readonly q = input<string>();

  protected readonly limits = POST_LIMITS;
  protected readonly categories = SKILL_CATEGORIES;
  protected readonly categoryLabels = CATEGORY_LABELS;

  // Filter state while the reader edits it, before "Search".
  protected readonly kindFilter = signal<string>('');
  protected readonly categoryFilter = signal<string>('');
  protected readonly skillFilter = signal<string>('');
  protected readonly textFilter = signal<string>('');

  protected readonly skills = signal<readonly Skill[]>([]);
  /** Skills in the chosen category, so the list stays short. */
  protected readonly skillOptions = computed(() => {
    const category = this.categoryFilter();
    return category ? this.skills().filter((skill) => skill.category === category) : this.skills();
  });

  protected readonly posts = signal<readonly Post[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly filtered = computed(() => !!(this.kindFilter() || this.categoryFilter() || this.skillFilter() || this.textFilter()));

  private request = 0;
  private pendingCursor: string | null = null;

  constructor() {
    void this.loadSkills();
  }

  ngOnChanges(): void {
    this.kindFilter.set(parseKind(this.kind()) ?? '');
    this.categoryFilter.set(parseCategory(this.category()) ?? '');
    this.skillFilter.set(parseSkillSlug(this.skill()) ?? '');
    this.textFilter.set(parseSearchText(this.q()) ?? '');
    void this.load(null);
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement | HTMLSelectElement).value;
  }

  protected pickCategory(category: string): void {
    this.categoryFilter.set(category);
    // A skill from another category would match nothing.
    const skill = this.skills().find((option) => option.slug === this.skillFilter());
    if (skill && category && skill.category !== category) {
      this.skillFilter.set('');
    }
  }

  protected search(): void {
    void this.router.navigate([], {
      queryParams: {
        kind: parseKind(this.kindFilter()) ?? null,
        category: parseCategory(this.categoryFilter()) ?? null,
        skill: parseSkillSlug(this.skillFilter()) ?? null,
        q: parseSearchText(this.textFilter()) ?? null,
      },
    });
  }

  protected clear(): void {
    this.kindFilter.set('');
    this.categoryFilter.set('');
    this.skillFilter.set('');
    this.textFilter.set('');
    this.search();
  }

  protected reload(): void {
    void this.load(this.pendingCursor);
  }

  protected more(): void {
    const cursor = this.nextCursor();
    if (cursor) {
      void this.load(cursor);
    }
  }

  private async loadSkills(): Promise<void> {
    try {
      this.skills.set(await this.api.skills());
    } catch {
      // The board still works without the skill list; the filter stays disabled.
    }
  }

  private async load(cursor: string | null): Promise<void> {
    const request = ++this.request;
    this.pendingCursor = cursor;
    this.loading.set(true);
    this.error.set(null);
    if (cursor === null) {
      this.posts.set([]);
      this.nextCursor.set(null);
    }
    const kind: PostKind | undefined = parseKind(this.kind());
    const category: SkillCategory | undefined = parseCategory(this.category());
    try {
      const page = await this.api.search({
        kind,
        category,
        skill: parseSkillSlug(this.skill()),
        q: parseSearchText(this.q()),
        cursor: cursor ?? undefined,
        limit: PAGE_SIZE,
      });
      if (request !== this.request) {
        return;
      }
      const shown = this.posts().length;
      this.posts.update((posts) => (cursor === null ? page.items : [...posts, ...page.items]));
      this.nextCursor.set(page.nextCursor);
      if (cursor !== null && page.items.length > 0) {
        // Keyboard users continue at the first new post instead of the button.
        void focusWhenPresent(`.posts > li:nth-child(${shown + 1}) h2`);
      }
    } catch (error) {
      if (request === this.request) {
        this.error.set(toApiError(error).message);
      }
    } finally {
      if (request === this.request) {
        this.loading.set(false);
      }
    }
  }
}
