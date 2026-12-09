import type { ElementRef, OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, inject, input, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';

import { toApiError } from '../../core/api/api-error';
import type {
  Match,
  MatchFeedbackReason,
  MatchFeedbackState,
  MatchReason,
  MatchResults,
  MatchVerdict,
} from '../../core/matching/matches.api';
import { MATCH_FEEDBACK_REASONS, MatchesApi } from '../../core/matching/matches.api';
import {
  FEEDBACK_REASON_LABELS,
  feedbackProblem,
  isAiAssisted,
  matchProblem,
  reasonText,
  scoreLabel,
  scorePercent,
  scoreRows,
  similarityText,
} from '../../core/matching/match-rules';
import type { Post } from '../../core/posts/posts.api';
import { PostsApi } from '../../core/posts/posts.api';
import { CATEGORY_LABELS, KIND_LABELS, formatMinutes } from '../../core/posts/post-rules';
import { InvitePanel } from '../exchanges/invite-panel';

const PICKER_SIZE = 50;

/**
 * `/matches?post=<id>`: other members' posts that complement one of yours,
 * ranked, with the reasons for each and a way to send an invitation. Without
 * a post it lists your published posts to choose from. Suggestions scored
 * with the embedding model are labelled as AI-assisted; "Compare" opens a
 * drawer with both posts side by side and the score factor by factor, and
 * each card asks whether the suggestion was useful (kept for evaluating the
 * ranking — it never reorders the list).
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
                  @if (aiAssisted(match)) {
                    <p class="ai-label" data-ai-label>AI-assisted suggestion</p>
                  }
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
                  <div class="match-actions">
                    <button type="button" class="button-secondary" (click)="compare(match)" [attr.aria-label]="'Compare with ' + match.post.title">
                      Compare
                    </button>
                  </div>
                  <div class="match-feedback" role="group" [attr.aria-label]="'Was ' + match.post.title + ' a useful suggestion?'">
                    <span>Useful suggestion?</span>
                    <button
                      type="button"
                      class="button-secondary"
                      data-verdict="helpful"
                      [attr.aria-pressed]="feedbackOf(match)?.verdict === 'helpful'"
                      [disabled]="pending() === match.post.id"
                      (click)="toggle(match, 'helpful')"
                    >
                      Helpful
                    </button>
                    <button
                      type="button"
                      class="button-secondary"
                      data-verdict="not_relevant"
                      [attr.aria-pressed]="feedbackOf(match)?.verdict === 'not_relevant'"
                      [disabled]="pending() === match.post.id"
                      (click)="toggle(match, 'not_relevant')"
                    >
                      Not relevant
                    </button>
                    @if (feedbackOf(match)?.verdict === 'not_relevant') {
                      <label>
                        <span class="visually-hidden">Why not relevant for {{ match.post.title }}</span>
                        <select
                          [disabled]="pending() === match.post.id"
                          (change)="setReason(match, $any($event.target).value)"
                        >
                          <option value="" [selected]="!feedbackOf(match)?.reason">Why not? (optional)</option>
                          @for (reason of feedbackReasons; track reason) {
                            <option [value]="reason" [selected]="feedbackOf(match)?.reason === reason">{{ reasonLabels[reason] }}</option>
                          }
                        </select>
                      </label>
                    }
                    <p class="field-hint" aria-live="polite">
                      @if (feedbackError()[match.post.id]; as problem) {
                        <span class="form-error">{{ problem }}</span>
                      } @else if (feedbackOf(match)) {
                        Thanks — this helps check the ranking. It doesn’t change this list.
                      }
                    </p>
                  </div>
                  <cs-invite-panel [post]="match.post" />
                </article>
              </li>
            }
          </ol>
        }

        <dialog #drawer class="drawer" aria-labelledby="compare-title" (close)="compared.set(null)">
          @if (compared(); as match) {
            <div class="drawer-heading">
              <h2 id="compare-title">Compare with “{{ match.post.title }}”</h2>
              <button type="button" class="button-secondary" (click)="closeCompare()">Close</button>
            </div>
            <p class="notice">{{ result.disclaimer }}.</p>
            <div class="compare-posts">
              @for (side of [result.post, match.post]; track side.id; let mine = $first) {
                <section class="compare-post" [attr.aria-label]="mine ? 'Your post' : 'Their post'">
                  <h3>{{ mine ? 'Your' : side.author.displayName + '’s' }} {{ kindLabels[side.kind].toLowerCase() }}</h3>
                  <p><strong>{{ side.title }}</strong></p>
                  <p class="field-hint">{{ side.skill.name }} · {{ categoryLabels[side.skill.category] }} · {{ minutes(side.sessionMinutes) }}</p>
                  @if (side.body) {
                    <p class="compare-body">{{ side.body }}</p>
                  }
                </section>
              }
            </div>
            <h3>How the score adds up</h3>
            <table class="score-table">
              <thead>
                <tr><th scope="col">Factor</th><th scope="col">This match</th><th scope="col">Weight</th><th scope="col">Adds</th></tr>
              </thead>
              <tbody>
                @for (row of rows(match, result); track row.key) {
                  <tr [attr.data-factor]="row.key">
                    <th scope="row">{{ row.label }}</th>
                    <td>{{ percent(row.value) }}%</td>
                    <td>{{ percent(row.weight) }}%</td>
                    <td>{{ points(row.adds) }}</td>
                  </tr>
                }
              </tbody>
              <tfoot>
                <tr><th scope="row" colspan="3">Score</th><td>{{ points(match.score) }} / 100</td></tr>
              </tfoot>
            </table>
            <p data-similarity [class.ai-label]="aiAssisted(match)">{{ similarity(match, result.embeddingModel) }}</p>
            <h3>Why this match</h3>
            <ul class="match-reasons">
              @for (reason of match.reasons; track reason.code) {
                <li>{{ reasonOf(reason, match) }}</li>
              }
            </ul>
            <p class="field-hint">Shared availability is shown without numbers. Times are checked again when you book a session.</p>
          }
        </dialog>

        <details class="match-method">
          <summary>How matches are ranked</summary>
          <p>
            Only members who pass every rule above are scored. The score adds up how well the skills and words fit
            ({{ percent(result.weights.compatibility) }}%), whether you could help them back
            ({{ percent(result.weights.reciprocal) }}%) and how much your weekly times overlap
            ({{ percent(result.weights.availability) }}%). Times are checked again when you book a session.
            Suggestions marked “AI-assisted” compare the post texts by meaning with an embedding model; the others compare shared
            words. Your “Helpful / Not relevant” answers are kept to check the ranking and never change who is shown.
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

  protected readonly feedbackReasons = MATCH_FEEDBACK_REASONS;
  protected readonly reasonLabels = FEEDBACK_REASON_LABELS;
  protected readonly aiAssisted = isAiAssisted;
  protected readonly similarity = similarityText;

  private readonly drawer = viewChild<ElementRef<HTMLDialogElement>>('drawer');

  protected readonly postId = signal<string | null>(null);
  /** The match shown in the compare drawer. */
  protected readonly compared = signal<Match | null>(null);
  /** Verdicts by suggested post id, starting from what the API returned. */
  protected readonly feedback = signal<Readonly<Record<string, MatchFeedbackState | null>>>({});
  protected readonly feedbackError = signal<Readonly<Record<string, string | undefined>>>({});
  /** The suggested post whose feedback is being saved. */
  protected readonly pending = signal<string | null>(null);
  protected readonly results = signal<MatchResults | null>(null);
  protected readonly ownPosts = signal<readonly Post[] | null>(null);
  protected readonly error = signal<string | null>(null);

  ngOnChanges(): void {
    const postId = this.post()?.trim() || null;
    this.postId.set(postId);
    this.results.set(null);
    this.error.set(null);
    this.compared.set(null);
    this.feedback.set({});
    this.feedbackError.set({});
    void (postId ? this.loadMatches(postId) : this.loadOwnPosts());
  }

  protected reasonOf(reason: MatchReason, match: Match): string {
    return reasonText(reason, match.post.kind);
  }

  protected feedbackOf(match: Match): MatchFeedbackState | null {
    return this.feedback()[match.post.id] ?? null;
  }

  protected rows(match: Match, results: MatchResults) {
    return scoreRows(match.components, results.weights);
  }

  /** A 0–1 contribution in points out of 100, one decimal. */
  protected points(value: number): string {
    return (Math.round(value * 1000) / 10).toFixed(1);
  }

  protected compare(match: Match): void {
    this.compared.set(match);
    const dialog = this.drawer()?.nativeElement;
    if (dialog && !dialog.open) {
      dialog.showModal();
    }
  }

  protected closeCompare(): void {
    this.drawer()?.nativeElement.close();
    this.compared.set(null);
  }

  /** Pressing the chosen verdict again withdraws it. */
  protected toggle(match: Match, verdict: MatchVerdict): Promise<void> {
    const current = this.feedbackOf(match);
    return current?.verdict === verdict
      ? this.saveFeedback(match, null)
      : this.saveFeedback(match, { verdict, reason: null });
  }

  protected setReason(match: Match, value: string): Promise<void> {
    const reason = (MATCH_FEEDBACK_REASONS as readonly string[]).includes(value) ? (value as MatchFeedbackReason) : null;
    return this.saveFeedback(match, { verdict: 'not_relevant', reason });
  }

  private async saveFeedback(match: Match, next: MatchFeedbackState | null): Promise<void> {
    const results = this.results();
    if (!results || this.pending()) {
      return;
    }

    const id = match.post.id;
    this.pending.set(id);
    this.feedbackError.update((errors) => ({ ...errors, [id]: undefined }));
    try {
      if (next) {
        const saved = await this.matches.setFeedback(results.post.id, id, next);
        this.feedback.update((all) => ({ ...all, [id]: { verdict: saved.verdict, reason: saved.reason } }));
      } else {
        await this.matches.removeFeedback(results.post.id, id);
        this.feedback.update((all) => ({ ...all, [id]: null }));
      }
    } catch (error) {
      const problem = toApiError(error);
      this.feedbackError.update((errors) => ({ ...errors, [id]: feedbackProblem(problem.code, problem.message) }));
    } finally {
      this.pending.set(null);
    }
  }

  private async loadMatches(postId: string): Promise<void> {
    try {
      const results = await this.matches.forPost(postId);
      if (this.postId() === postId) {
        this.feedback.set(Object.fromEntries(results.items.map((match) => [match.post.id, match.feedback ?? null])));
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
