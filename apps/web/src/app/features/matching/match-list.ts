import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';

import { toApiError } from '../../core/api/api-error';
import type { Match, MatchReason, MatchResults } from '../../core/matching/matches.api';
import { MatchesApi } from '../../core/matching/matches.api';
import { matchProblem, reasonText, scoreLabel, scorePercent } from '../../core/matching/match-rules';
import type { Post } from '../../core/posts/posts.api';
import { PostsApi } from '../../core/posts/posts.api';
import { CATEGORY_LABELS, KIND_LABELS, formatMinutes } from '../../core/posts/post-rules';
import { InvitePanel } from '../exchanges/invite-panel';

const PICKER_SIZE = 50;

/**
 * `/matches?post=<id>`: other members' posts that complement one of yours,
 * ranked, with the reasons for each and a way to send an invitation. Without
 * a post it lists your published posts to choose from.
 */
@Component({
  selector: 'cs-match-list',
  imports: [InvitePanel, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="matches-title">
      <div class="board-heading">
        <h1 id="matches-title">Matches</h1>
        <div class="actions">
          <a routerLink="/board/mine">Your posts</a>
          <a routerLink="/board">Back to the board</a>
        </div>
      </div>

      @if (error(); as message) {
        <p class="form-error" role="alert">{{ message }}</p>
      }

      @if (results(); as result) {
        <p class="match-for">
          For your {{ kindLabels[result.post.kind].toLowerCase() }}
          <strong>{{ result.post.title }}</strong> ({{ result.post.skill.name }}).
          <a routerLink="/matches">Choose another post</a>
        </p>
        <p class="notice">{{ result.disclaimer }}. Hidden profiles, blocked members and members without a shared language are never suggested.</p>

        @if (result.items.length === 0) {
          <div class="empty-state" role="status">
            <h2>No matches yet</h2>
            <p>
              Nobody has published {{ result.post.kind === 'request' ? 'an offer' : 'a request' }} in
              {{ categoryLabels[result.post.skill.category] }} that fits right now. You could:
            </p>
            <ul>
              <li>check back later — new posts are matched every time you open this page;</li>
              <li><a [routerLink]="['/board', result.post.id, 'edit']">describe your post in more detail</a>, so shared words can count;</li>
              <li><a routerLink="/availability">set your weekly availability</a>, so overlapping times can count.</li>
            </ul>
          </div>
        } @else {
          <p class="status" role="status">
            {{ result.items.length === 1 ? '1 match' : result.items.length + ' matches' }}, best first.
          </p>
          <ol class="plain-list posts">
            @for (match of result.items; track match.post.id) {
              <li>
                <article class="post-card" [attr.aria-labelledby]="'match-' + match.post.id">
                  <p class="post-meta">
                    <span class="post-kind" [class.post-kind-request]="match.post.kind === 'request'">{{ kindLabels[match.post.kind] }}</span>
                    <span>{{ match.post.skill.name }} · {{ categoryLabels[match.post.skill.category] }}</span>
                    <span>{{ minutes(match.post.sessionMinutes) }}</span>
                  </p>
                  <h2 class="post-title" [id]="'match-' + match.post.id">{{ match.post.title }}</h2>
                  <p class="field-hint">
                    By <a [routerLink]="['/members', match.post.author.id]">{{ match.post.author.displayName }}</a>
                  </p>
                  <p class="match-score">
                    <span>{{ label(match.score) }}</span>
                    <meter min="0" max="100" [value]="percent(match.score)" [attr.aria-label]="'Match score ' + percent(match.score) + ' out of 100'"></meter>
                    <span aria-hidden="true">{{ percent(match.score) }}/100</span>
                  </p>
                  <h3 class="visually-hidden">Why this match</h3>
                  <ul class="match-reasons" [attr.aria-label]="'Why ' + match.post.title + ' matches'">
                    @for (reason of match.reasons; track reason.code) {
                      <li [attr.data-reason]="reason.code">{{ reasonOf(reason, match) }}</li>
                    }
                  </ul>
                  <cs-invite-panel [post]="match.post" />
                </article>
              </li>
            }
          </ol>
        }

        <details class="match-method">
          <summary>How matches are ranked</summary>
          <p>
            Only members who pass every rule above are scored. The score adds up how well the skills and words fit
            ({{ percent(result.weights.compatibility) }}%), whether you could help them back
            ({{ percent(result.weights.reciprocal) }}%) and how much your weekly times overlap
            ({{ percent(result.weights.availability) }}%). Times are checked again when you book a session.
            Ranking version: {{ result.modelVersion }}.
          </p>
        </details>
      } @else if (postId()) {
        @if (!error()) {
          <p aria-live="polite">Finding matches…</p>
        }
      } @else if (ownPosts(); as posts) {
        @if (posts.length === 0) {
          <p>Matches are found for your published offers and requests. <a routerLink="/board/new">Publish your first post</a>.</p>
        } @else {
          <p>Choose one of your published posts to see who complements it.</p>
          <ul class="plain-list">
            @for (post of posts; track post.id) {
              <li>
                <div>
                  <strong>{{ post.title }}</strong>
                  <p class="field-hint">{{ kindLabels[post.kind] }} · {{ post.skill.name }}</p>
                </div>
                <a [routerLink]="['/matches']" [queryParams]="{ post: post.id }">Find matches<span class="visually-hidden"> for {{ post.title }}</span></a>
              </li>
            }
          </ul>
        }
      } @else if (!error()) {
        <p aria-live="polite">Loading your posts…</p>
      }
    </section>
  `,
})
export class MatchList implements OnChanges {
  private readonly matches = inject(MatchesApi);
  private readonly posts = inject(PostsApi);

  /** `?post=` — one of the caller's published posts. */
  readonly post = input<string>();

  protected readonly kindLabels = KIND_LABELS;
  protected readonly categoryLabels = CATEGORY_LABELS;
  protected readonly minutes = formatMinutes;
  protected readonly percent = scorePercent;
  protected readonly label = scoreLabel;

  protected readonly postId = signal<string | null>(null);
  protected readonly results = signal<MatchResults | null>(null);
  protected readonly ownPosts = signal<readonly Post[] | null>(null);
  protected readonly error = signal<string | null>(null);

  ngOnChanges(): void {
    const postId = this.post()?.trim() || null;
    this.postId.set(postId);
    this.results.set(null);
    this.error.set(null);
    void (postId ? this.loadMatches(postId) : this.loadOwnPosts());
  }

  protected reasonOf(reason: MatchReason, match: Match): string {
    return reasonText(reason, match.post.kind);
  }

  private async loadMatches(postId: string): Promise<void> {
    try {
      const results = await this.matches.forPost(postId);
      if (this.postId() === postId) {
        this.results.set(results);
      }
    } catch (error) {
      const problem = toApiError(error);
      this.error.set(matchProblem(problem.code, problem.message));
      if (problem.code === 'matches.post_not_found' || problem.code === 'matches.post_not_published') {
        this.postId.set(null);
        await this.loadOwnPosts();
      }
    }
  }

  private async loadOwnPosts(): Promise<void> {
    try {
      this.ownPosts.set((await this.posts.mine('published', 0, PICKER_SIZE)).items);
    } catch (error) {
      this.error.set(toApiError(error).message);
    }
  }
}
