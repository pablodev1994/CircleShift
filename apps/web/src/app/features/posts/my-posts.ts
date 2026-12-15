import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import type { OwnPostsPage, Post } from '../../core/posts/posts.api';
import { POST_STATUSES, PostsApi } from '../../core/posts/posts.api';
import { KIND_LABELS, STATUS_LABELS, formatMinutes, parseStatus } from '../../core/posts/post-rules';

const PAGE_SIZE = 20;

/** The signed-in member's posts in every status, with publish and archive. */
@Component({
  selector: 'cs-my-posts',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="mine-title">
      <div class="board-heading">
        <h1 id="mine-title">Your posts</h1>
        <div class="actions">
          <a class="button" routerLink="/board/new">New post</a>
          <a routerLink="/board">Back to the board</a>
        </div>
      </div>

      <nav aria-label="Filter by status" class="actions status-filter">
        <a routerLink="/board/mine" [attr.aria-current]="!statusFilter() ? 'page' : null">All</a>
        @for (status of statuses; track status) {
          <a routerLink="/board/mine" [queryParams]="{ status }" [attr.aria-current]="statusFilter() === status ? 'page' : null">
            {{ statusLabels[status] }}
          </a>
        }
      </nav>

      <p class="status" role="status" id="mine-status" tabindex="-1">{{ notice() }}</p>

      @if (error(); as message) {
        <p class="form-error" role="alert">{{ message }}</p>
      }
      @if (page(); as result) {
        @if (result.items.length === 0) {
          <p>No posts here yet. <a routerLink="/board/new">Write your first offer or request</a>.</p>
        }
        <ul class="plain-list">
          @for (post of result.items; track post.id) {
            <li [attr.data-post]="post.id">
              <div>
                <strong>{{ post.title }}</strong>
                <p class="field-hint">
                  {{ statusLabels[post.status] }} · {{ kindLabels[post.kind] }} · {{ post.skill.name }} ·
                  {{ minutes(post.sessionMinutes) }}
                </p>
              </div>
              @if (confirming() === post.id) {
                <div class="actions" role="group" [attr.aria-label]="'Archive ' + post.title + '?'">
                  <span>Archive it? Archived posts cannot be published again.</span>
                  <button type="button" class="button-danger" [disabled]="busy()" (click)="archive(post)">Archive</button>
                  <button type="button" class="button-secondary" (click)="cancelArchive(post)">Cancel</button>
                </div>
              } @else {
                <div class="actions">
                  @if (post.status === 'draft' || post.status === 'published') {
                    <a [routerLink]="['/board', post.id, 'edit']" [attr.aria-label]="'Edit ' + post.title">Edit</a>
                  }
                  @if (post.status === 'hidden') {
                    <a routerLink="/decisions">See the decision<span class="visually-hidden"> about {{ post.title }}</span></a>
                  }
                  @if (post.status === 'published') {
                    <a [routerLink]="['/matches']" [queryParams]="{ post: post.id }">
                      Find matches<span class="visually-hidden"> for {{ post.title }}</span>
                    </a>
                  }
                  @if (post.status === 'draft') {
                    <button type="button" class="button-secondary" [disabled]="busy()" (click)="publish(post)">
                      Publish<span class="visually-hidden"> {{ post.title }}</span>
                    </button>
                  }
                  @if (post.status !== 'archived') {
                    <button type="button" class="button-secondary" [disabled]="busy()" (click)="confirmArchive(post)">
                      Archive<span class="visually-hidden"> {{ post.title }}</span>
                    </button>
                  }
                </div>
              }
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
      } @else if (!error()) {
        <p aria-live="polite">Loading your posts…</p>
      }
    </section>
  `,
})
export class MyPosts implements OnChanges {
  private readonly api = inject(PostsApi);
  private readonly router = inject(Router);

  readonly status = input<string>();
  readonly offset = input<string>();
  /** Set by the editor after a save, to confirm it here. */
  readonly saved = input<string>();

  protected readonly statuses = POST_STATUSES;
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly kindLabels = KIND_LABELS;
  protected readonly minutes = formatMinutes;

  protected readonly statusFilter = signal<string | undefined>(undefined);
  protected readonly page = signal<OwnPostsPage | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  protected readonly confirming = signal<string | null>(null);

  ngOnChanges(): void {
    this.statusFilter.set(parseStatus(this.status()));
    void this.load();
  }

  protected go(offset: number): void {
    void this.router.navigate([], { queryParams: { offset: offset > 0 ? offset : null, saved: null }, queryParamsHandling: 'merge' });
  }

  protected async publish(post: Post): Promise<void> {
    await this.change(post, () => this.api.publish(post.id, post.version), `"${post.title}" is published.`);
  }

  protected confirmArchive(post: Post): void {
    this.confirming.set(post.id);
    void focusWhenPresent(`[data-post="${post.id}"] .button-danger`);
  }

  protected cancelArchive(post: Post): void {
    this.confirming.set(null);
    void focusWhenPresent(`[data-post="${post.id}"] .actions button`);
  }

  protected async archive(post: Post): Promise<void> {
    await this.change(post, () => this.api.archive(post.id, post.version), `"${post.title}" is archived.`);
  }

  private async change(post: Post, action: () => Promise<Post>, done: string): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      await action();
      this.confirming.set(null);
      await this.load();
      this.notice.set(done);
    } catch (error) {
      const problem = toApiError(error);
      this.error.set(
        problem.code === 'post.profile_hidden'
          ? `${problem.message} You can change it on your profile page.`
          : problem.code === 'post.stale_version'
            ? 'This post changed in another tab. The list has been refreshed; try again.'
            : problem.message,
      );
      this.confirming.set(null);
      await this.load();
    } finally {
      this.busy.set(false);
      void focusWhenPresent('#mine-status');
    }
  }

  private async load(): Promise<void> {
    const offset = Number.parseInt(this.offset() ?? '0', 10);
    try {
      const page = await this.api.mine(
        parseStatus(this.status()),
        Number.isFinite(offset) && offset > 0 ? offset : 0,
        PAGE_SIZE,
      );
      this.page.set(page);
      const saved = page.items.find((post) => post.id === this.saved());
      this.notice.set(saved ? `"${saved.title}" is saved as ${STATUS_LABELS[saved.status].toLowerCase()}.` : '');
    } catch (error) {
      this.error.set(toApiError(error).message);
    }
  }
}
