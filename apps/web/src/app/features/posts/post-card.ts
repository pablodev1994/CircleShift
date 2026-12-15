import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';

import { SessionService } from '../../core/auth/session.service';
import type { Post } from '../../core/posts/posts.api';
import { CATEGORY_LABELS, KIND_LABELS, formatMinutes } from '../../core/posts/post-rules';
import { InvitePanel } from '../exchanges/invite-panel';
import { ReportButton } from '../moderation/report-button';

/** One offer or request on the board; signed-in members can invite the author from it. */
@Component({
  selector: 'cs-post-card',
  imports: [InvitePanel, ReportButton, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let item = post();
    <article class="post-card" [attr.aria-labelledby]="'post-' + item.id">
      <p class="post-meta">
        <span class="post-kind" [class.post-kind-request]="item.kind === 'request'">{{ kindLabels[item.kind] }}</span>
        <span>{{ item.skill.name }} · {{ categoryLabels[item.skill.category] }}</span>
        <span>{{ minutes(item.sessionMinutes) }}</span>
      </p>
      <h2 class="post-title" [id]="'post-' + item.id">{{ item.title }}</h2>
      @if (item.body) {
        <p class="post-body">{{ item.body }}</p>
      }
      <p class="field-hint">
        By <a [routerLink]="['/members', item.author.id]">{{ item.author.displayName }}</a>
      </p>
      @if (canInvite()) {
        <cs-invite-panel [post]="item" />
        <cs-report-button targetKind="post" [targetId]="item.id" />
      }
    </article>
  `,
})
export class PostCard {
  private readonly session = inject(SessionService);

  readonly post = input.required<Post>();

  /** Only for someone else's published post; the API checks visibility, blocks and limits. */
  protected readonly canInvite = computed(() => {
    const me = this.session.me();
    const post = this.post();
    return me !== null && post.status === 'published' && post.author.id !== me.id;
  });

  protected readonly kindLabels = KIND_LABELS;
  protected readonly categoryLabels = CATEGORY_LABELS;
  protected readonly minutes = formatMinutes;
}
