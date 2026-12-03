import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

import type { Post } from '../../core/posts/posts.api';
import { CATEGORY_LABELS, KIND_LABELS, formatMinutes } from '../../core/posts/post-rules';

/** One offer or request on the board. */
@Component({
  selector: 'cs-post-card',
  imports: [RouterLink],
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
    </article>
  `,
})
export class PostCard {
  readonly post = input.required<Post>();

  protected readonly kindLabels = KIND_LABELS;
  protected readonly categoryLabels = CATEGORY_LABELS;
  protected readonly minutes = formatMinutes;
}
