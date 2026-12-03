import { ChangeDetectionStrategy, Component, ElementRef, computed, inject, input, signal } from '@angular/core';
import type { OnInit } from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Location } from '@angular/common';
import { Router, RouterLink } from '@angular/router';

import { focusElement } from '../../core/a11y/focus';
import type { ApiError } from '../../core/api/api-error';
import { toApiError } from '../../core/api/api-error';
import { fieldMessage } from '../../core/forms/form-errors';
import type { Post, PostContent, PostKind, Skill, SkillCategory } from '../../core/posts/posts.api';
import { PostsApi, SKILL_CATEGORIES } from '../../core/posts/posts.api';
import {
  CATEGORY_LABELS,
  POST_LIMITS,
  SESSION_MINUTE_OPTIONS,
  STATUS_LABELS,
  formatMinutes,
  postFieldForCode,
} from '../../core/posts/post-rules';
import { multiLine, singleLine, trimmedLength } from '../../core/profile/profile-rules';

interface SkillGroup {
  readonly category: SkillCategory;
  readonly skills: readonly Skill[];
}

/** Create a post (`/board/new`) or edit one of yours (`/board/:id/edit`). */
@Component({
  selector: 'cs-post-editor',
  imports: [ReactiveFormsModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="form-page" aria-labelledby="editor-title">
      <h1 id="editor-title">{{ post() ? 'Edit post' : 'New post' }}</h1>
      @if (post(); as current) {
        <p class="field-hint">Status: {{ statusLabels[current.status] }} · version {{ current.version }}</p>
      }

      @if (loadError(); as message) {
        <p class="form-error" role="alert">{{ message }}</p>
        <p><a routerLink="/board/mine">Back to your posts</a></p>
      } @else if (ready()) {
        @if (formError(); as problem) {
          <div class="form-error" role="alert" id="editor-error" tabindex="-1">
            <p>{{ problem.message }}</p>
            @if (problem.code === 'post.stale_version') {
              <button type="button" class="button-secondary" (click)="reloadLatest()">Load the latest version</button>
            }
            @if (problem.code === 'post.profile_hidden') {
              <p><a routerLink="/profile">Change who can see your profile</a>, then publish. Your draft is saved.</p>
            }
          </div>
        }

        <form [formGroup]="form" (ngSubmit)="save(false)" novalidate>
          <fieldset class="field">
            <legend>Type</legend>
            <label class="radio">
              <input type="radio" formControlName="kind" value="offer" />
              <span>Offer — I can help with this</span>
            </label>
            <label class="radio">
              <input type="radio" formControlName="kind" value="request" />
              <span>Request — I want to learn this</span>
            </label>
          </fieldset>

          <div class="field">
            <label for="post-skill">Skill</label>
            <select
              id="post-skill"
              formControlName="skill"
              [attr.aria-invalid]="!!message(form.controls.skill, 'Skill')"
              [attr.aria-describedby]="message(form.controls.skill, 'Skill') ? 'post-skill-error' : null"
            >
              <option value="">Choose a skill</option>
              @for (group of skillGroups(); track group.category) {
                <optgroup [label]="categoryLabels[group.category]">
                  @for (skill of group.skills; track skill.slug) {
                    <option [value]="skill.slug">{{ skill.name }}</option>
                  }
                </optgroup>
              }
            </select>
            @if (message(form.controls.skill, 'Skill'); as error) {
              <p class="field-error" id="post-skill-error">{{ error }}</p>
            }
          </div>

          <div class="field">
            <label for="post-title">Title</label>
            <input
              id="post-title"
              type="text"
              formControlName="title"
              [maxLength]="limits.titleMax"
              [attr.aria-invalid]="!!message(form.controls.title, 'Title')"
              aria-describedby="post-title-hint"
            />
            <p class="field-hint" id="post-title-hint">{{ limits.titleMin }}–{{ limits.titleMax }} characters, one line.</p>
            @if (message(form.controls.title, 'Title'); as error) {
              <p class="field-error">{{ error }}</p>
            }
          </div>

          <div class="field">
            <label for="post-body">Description <span class="field-hint">(optional)</span></label>
            <textarea
              id="post-body"
              rows="6"
              formControlName="body"
              [maxLength]="limits.bodyMax"
              [attr.aria-invalid]="!!message(form.controls.body, 'Description')"
              aria-describedby="post-body-count"
            ></textarea>
            <p class="field-hint" id="post-body-count">{{ bodyLength() }} / {{ limits.bodyMax }} characters</p>
            @if (message(form.controls.body, 'Description'); as error) {
              <p class="field-error">{{ error }}</p>
            }
          </div>

          <div class="field">
            <label for="post-minutes">Session length</label>
            <select id="post-minutes" formControlName="sessionMinutes">
              @for (minutes of minuteOptions; track minutes) {
                <option [ngValue]="minutes">{{ formatMinutes(minutes) }}</option>
              }
            </select>
            @if (message(form.controls.sessionMinutes, 'Session length'); as error) {
              <p class="field-error">{{ error }}</p>
            }
          </div>

          <div class="actions">
            @if (canPublish()) {
              <button class="button" type="button" [disabled]="saving()" (click)="save(true)">
                {{ post() ? 'Save and publish' : 'Publish' }}
              </button>
            }
            <button [class]="canPublish() ? 'button-secondary' : 'button'" type="submit" [disabled]="saving()">
              {{ post() ? 'Save changes' : 'Save draft' }}
            </button>
            <a routerLink="/board/mine">Cancel</a>
          </div>
          <p class="status" role="status">{{ saving() ? 'Saving…' : '' }}</p>
        </form>
      } @else {
        <p aria-live="polite">Loading…</p>
      }
    </section>
  `,
})
export class PostEditor implements OnInit {
  private readonly api = inject(PostsApi);
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  /** Route parameter on `/board/:id/edit`; absent on `/board/new`. */
  readonly id = input<string>();

  protected readonly limits = POST_LIMITS;
  protected readonly minuteOptions = SESSION_MINUTE_OPTIONS;
  protected readonly categoryLabels = CATEGORY_LABELS;
  protected readonly statusLabels = STATUS_LABELS;
  protected readonly formatMinutes = formatMinutes;
  protected readonly message = fieldMessage;

  protected readonly skills = signal<readonly Skill[]>([]);
  protected readonly skillGroups = computed<readonly SkillGroup[]>(() =>
    SKILL_CATEGORIES.map((category) => ({
      category,
      skills: this.skills().filter((skill) => skill.category === category),
    })).filter((group) => group.skills.length > 0),
  );
  protected readonly post = signal<Post | null>(null);
  protected readonly ready = signal(false);
  protected readonly loadError = signal<string | null>(null);
  protected readonly formError = signal<ApiError | null>(null);
  protected readonly saving = signal(false);
  protected readonly bodyLength = signal(0);
  /** New posts and drafts can be published from here; published posts just save. */
  protected readonly canPublish = computed(() => {
    const post = this.post();
    return post === null || post.status === 'draft';
  });

  protected readonly form = inject(NonNullableFormBuilder).group({
    kind: ['offer' as PostKind, Validators.required],
    skill: ['', Validators.required],
    title: ['', [Validators.required, trimmedLength(POST_LIMITS.titleMin, POST_LIMITS.titleMax), singleLine]],
    body: ['', [Validators.maxLength(POST_LIMITS.bodyMax), multiLine]],
    sessionMinutes: [60, Validators.required],
  });

  constructor() {
    this.form.controls.body.valueChanges.subscribe((value) => this.bodyLength.set(value.length));
  }

  ngOnInit(): void {
    void this.load();
  }

  protected async save(publish: boolean): Promise<void> {
    this.formError.set(null);
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.focusFirstInvalid();
      return;
    }

    const value = this.form.getRawValue();
    const content: PostContent = {
      kind: value.kind,
      skill: value.skill,
      title: value.title.trim(),
      body: value.body.trim() || null,
      sessionMinutes: value.sessionMinutes,
    };
    const existing = this.post();
    this.saving.set(true);
    try {
      let saved = existing
        ? await this.api.edit(existing.id, existing.version, content)
        : await this.api.create(content, false);
      this.post.set(saved);
      if (publish) {
        saved = await this.api.publish(saved.id, saved.version);
        this.post.set(saved);
      }
      await this.router.navigate(['/board/mine'], { queryParams: { saved: saved.id } });
    } catch (error) {
      this.showError(toApiError(error));
      // A failed publish after a successful save leaves a draft; point the
      // URL at it without reloading the page, so the error stays visible.
      const saved = this.post();
      if (!existing && saved) {
        this.location.replaceState(`/board/${saved.id}/edit`);
      }
    } finally {
      this.saving.set(false);
    }
  }

  protected async reloadLatest(): Promise<void> {
    const id = this.post()?.id;
    if (!id) return;
    this.formError.set(null);
    try {
      this.fill(await this.api.get(id));
    } catch (error) {
      this.loadError.set(toApiError(error).message);
    }
  }

  private async load(): Promise<void> {
    try {
      const id = this.id();
      const [skills, post] = await Promise.all([this.api.skills(), id ? this.api.get(id) : Promise.resolve(null)]);
      this.skills.set(skills);
      if (post) {
        if (post.status === 'archived') {
          this.loadError.set('Archived posts cannot be edited.');
          return;
        }
        this.fill(post);
      }
      this.ready.set(true);
    } catch (error) {
      const problem = toApiError(error);
      this.loadError.set(problem.status === 404 ? 'This post does not exist or is not yours.' : problem.message);
    }
  }

  private fill(post: Post): void {
    this.post.set(post);
    this.form.reset({
      kind: post.kind,
      skill: post.skill.slug,
      title: post.title,
      body: post.body,
      sessionMinutes: post.sessionMinutes,
    });
  }

  private showError(problem: ApiError): void {
    const field = postFieldForCode(problem.code);
    const control = field ? this.form.get(field) : null;
    if (control) {
      control.setErrors({ ...(control.errors ?? {}), server: problem.message });
      control.markAsTouched();
      this.focusFirstInvalid();
      return;
    }
    this.formError.set(problem);
    setTimeout(() => {
      const banner = this.host.nativeElement.querySelector<HTMLElement>('#editor-error');
      if (banner) focusElement(banner);
    });
  }

  private focusFirstInvalid(): void {
    setTimeout(() => {
      const invalid = this.host.nativeElement.querySelector<HTMLElement>('.ng-invalid:not(form):not(fieldset)');
      if (invalid) focusElement(invalid);
    });
  }
}
