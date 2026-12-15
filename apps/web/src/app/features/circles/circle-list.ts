import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import { SessionService } from '../../core/auth/session.service';
import { CIRCLE_LIMITS, circleNameProblem, descriptionProblem } from '../../core/circles/circle-rules';
import type { Circle } from '../../core/circles/circles.api';
import { CirclesApi } from '../../core/circles/circles.api';
import { formatInstant } from '../../core/exchanges/exchange-rules';
import { CATEGORY_LABELS, parseCategory } from '../../core/posts/post-rules';
import type { SkillCategory } from '../../core/posts/posts.api';
import { SKILL_CATEGORIES } from '../../core/posts/posts.api';

const PAGE_SIZE = 20;

/**
 * Circles members can join, filtered by topic or to the caller's own circles
 * (`?topic=&mine=1` in the URL). Members with `circles.manage` also get a
 * form to start a circle; the API checks the permission again.
 */
@Component({
  selector: 'cs-circle-list',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="circles-title">
      <div class="board-heading">
        <h1 id="circles-title">Circles</h1>
        @if (canHost()) {
          <button type="button" class="button" (click)="toggleCreate()" [attr.aria-expanded]="creating()" aria-controls="circle-create">
            {{ creating() ? 'Close the form' : 'Start a circle' }}
          </button>
        }
      </div>
      <p class="field-hint">Small groups around one topic that meet at events with a fixed number of seats.</p>

      @if (creating()) {
        <form id="circle-create" class="form-page" aria-labelledby="circle-create-title" (submit)="$event.preventDefault(); create()" novalidate>
          <h2 id="circle-create-title">Start a circle</h2>
          @if (createError(); as message) {
            <div class="form-error" role="alert" id="circle-create-error" tabindex="-1"><p>{{ message }}</p></div>
          }
          <div class="field">
            <label for="circle-name">Name</label>
            <input
              id="circle-name"
              [maxLength]="limits.nameMax"
              [value]="name()"
              (input)="name.set(value($event))"
              [attr.aria-invalid]="nameError() ? 'true' : null"
              [attr.aria-describedby]="nameError() ? 'circle-name-error' : 'circle-name-hint'"
            />
            <p class="field-hint" id="circle-name-hint">{{ limits.nameMin }}–{{ limits.nameMax }} characters, unique across CircleShift.</p>
            @if (nameError(); as message) {
              <p class="field-error" id="circle-name-error">{{ message }}</p>
            }
          </div>
          <div class="field">
            <label for="circle-topic">Topic</label>
            <select id="circle-topic" (change)="newTopic.set(value($event))">
              @for (option of categories; track option) {
                <option [value]="option" [selected]="option === newTopic()">{{ categoryLabels[option] }}</option>
              }
            </select>
          </div>
          <div class="field">
            <label for="circle-description">What the circle is about</label>
            <textarea
              id="circle-description"
              rows="4"
              [maxLength]="limits.descriptionMax"
              [value]="description()"
              (input)="description.set(value($event))"
              aria-describedby="circle-description-hint"
            ></textarea>
            <p class="field-hint" id="circle-description-hint">Optional, at most {{ limits.descriptionMax }} characters.</p>
          </div>
          <div class="actions">
            <button type="submit" class="button" [disabled]="busy()">Start the circle</button>
          </div>
        </form>
      }

      <form class="search" role="search" aria-label="Filter circles" (submit)="$event.preventDefault(); search()">
        <div class="field">
          <label for="circles-topic">Topic</label>
          <select id="circles-topic" (change)="topicFilter.set(value($event))">
            <option value="" [selected]="topicFilter() === ''">Any topic</option>
            @for (option of categories; track option) {
              <option [value]="option" [selected]="option === topicFilter()">{{ categoryLabels[option] }}</option>
            }
          </select>
        </div>
        <div class="field-check">
          <input id="circles-mine" type="checkbox" [checked]="mineFilter()" (change)="mineFilter.set($any($event.target).checked)" />
          <label for="circles-mine">Only circles I belong to</label>
        </div>
        <button class="button" type="submit">Show circles</button>
      </form>

      @if (error(); as message) {
        <div class="form-error" role="alert">
          <p>{{ message }}</p>
          <button type="button" class="button-secondary" (click)="reload()">Try again</button>
        </div>
      } @else if (loading() && circles().length === 0) {
        <p aria-live="polite">Loading circles…</p>
      } @else {
        <p id="circles-status" role="status" tabindex="-1">
          @if (circles().length === 0) {
            No circles match yet.
          } @else {
            Showing {{ circles().length }} of {{ total() }} {{ total() === 1 ? 'circle' : 'circles' }}.
          }
        </p>
        <ul class="plain-list posts">
          @for (circle of circles(); track circle.id) {
            <li>
              <article class="post-card" [attr.aria-labelledby]="'circle-' + circle.id">
                <h2 class="post-title" [id]="'circle-' + circle.id">
                  <a [routerLink]="['/circles', circle.id]">{{ circle.name }}</a>
                </h2>
                <p class="post-meta">
                  {{ categoryLabels[circle.topic] }} · {{ circle.memberCount }} {{ circle.memberCount === 1 ? 'member' : 'members' }}
                  @if (circle.myRole === 'organizer') {
                    · you organize it
                  } @else if (circle.myRole === 'member') {
                    · you are a member
                  }
                </p>
                <p class="post-meta">
                  @if (circle.nextEventAt) {
                    Next event {{ when(circle.nextEventAt) }}
                  } @else {
                    No event planned
                  }
                </p>
              </article>
            </li>
          }
        </ul>
        @if (circles().length < total()) {
          <button type="button" class="button-secondary" [disabled]="loading()" (click)="more()">
            {{ loading() ? 'Loading…' : 'Show more' }}
          </button>
        }
      }
    </section>
  `,
})
export class CircleList implements OnChanges {
  private readonly api = inject(CirclesApi);
  private readonly router = inject(Router);
  protected readonly session = inject(SessionService);

  /** Query parameters, bound by the router. */
  readonly topic = input<string>();
  readonly mine = input<string>();

  protected readonly circles = signal<readonly Circle[]>([]);
  protected readonly total = signal(0);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly topicFilter = signal<string>('');
  protected readonly mineFilter = signal(false);

  protected readonly creating = signal(false);
  protected readonly busy = signal(false);
  protected readonly name = signal('');
  protected readonly newTopic = signal<string>(SKILL_CATEGORIES[0]);
  protected readonly description = signal('');
  protected readonly createError = signal<string | null>(null);
  protected readonly nameError = signal<string | null>(null);

  protected readonly canHost = computed(() => this.session.me()?.permissions.includes('circles.manage') ?? false);
  protected readonly categories = SKILL_CATEGORIES;
  protected readonly categoryLabels = CATEGORY_LABELS;
  protected readonly limits = CIRCLE_LIMITS;
  protected readonly when = (iso: string): string => formatInstant(iso);

  private topicLoaded: SkillCategory | null = null;
  private mineLoaded = false;

  ngOnChanges(): void {
    this.topicLoaded = parseCategory(this.topic()) ?? null;
    this.mineLoaded = this.mine() === '1';
    this.topicFilter.set(this.topicLoaded ?? '');
    this.mineFilter.set(this.mineLoaded);
    void this.load(0);
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement).value;
  }

  protected search(): void {
    void this.router.navigate([], {
      queryParams: { topic: parseCategory(this.topicFilter()) ?? null, mine: this.mineFilter() ? '1' : null },
    });
  }

  protected reload(): void {
    void this.load(0);
  }

  protected more(): void {
    void this.load(this.circles().length);
  }

  protected toggleCreate(): void {
    this.creating.update((open) => !open);
    if (this.creating()) void focusWhenPresent('#circle-name');
  }

  protected async create(): Promise<void> {
    const problem = circleNameProblem(this.name());
    this.nameError.set(problem);
    const descriptionError = descriptionProblem(this.description());
    const topic = parseCategory(this.newTopic());
    if (problem || descriptionError || !topic) {
      this.createError.set(problem ?? descriptionError ?? 'Choose a topic.');
      void focusWhenPresent('#circle-create-error');
      return;
    }

    this.busy.set(true);
    this.createError.set(null);
    try {
      const description = this.description().trim();
      const created = await this.api.create(this.name().trim(), topic, description === '' ? null : description);
      await this.router.navigate(['/circles', created.id]);
    } catch (error) {
      const failure = toApiError(error);
      if (failure.code === 'circle.name_taken') this.nameError.set(failure.message);
      this.createError.set(failure.message);
      void focusWhenPresent('#circle-create-error');
    } finally {
      this.busy.set(false);
    }
  }

  private async load(offset: number): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const page = await this.api.list({ topic: this.topicLoaded, mine: this.mineLoaded }, offset, PAGE_SIZE);
      this.circles.update((items) => (offset === 0 ? page.items : [...items, ...page.items]));
      this.total.set(page.total);
    } catch (error) {
      this.error.set(toApiError(error).message);
    } finally {
      this.loading.set(false);
    }
  }
}
