import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import type { Post, Skill } from '../../core/posts/posts.api';
import { PostEditor } from './post-editor';

const react: Skill = { id: 's1', slug: 'react', name: 'React', category: 'technology' };
const gardening: Skill = { id: 's2', slug: 'gardening', name: 'Gardening', category: 'home' };
const skills: Skill[] = [react, gardening];

const draft: Post = {
  id: 'p1',
  kind: 'offer',
  status: 'draft',
  title: 'React pairing',
  body: 'Hooks and forms',
  sessionMinutes: 45,
  version: 3,
  author: { id: 'm1', displayName: 'Laura' },
  skill: react,
  createdAt: '2026-12-01T10:00:00Z',
  updatedAt: '2026-12-01T10:00:00Z',
  publishedAt: null,
  archivedAt: null,
};

describe('PostEditor', () => {
  let fixture: ComponentFixture<PostEditor>;
  let http: HttpTestingController;
  let el: HTMLElement;
  let navigate: jasmine.Spy;

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }

  async function render(id?: string, existing?: Post): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [PostEditor],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    navigate = spyOn(TestBed.inject(Router), 'navigate').and.resolveTo(true);
    fixture = TestBed.createComponent(PostEditor);
    if (id) fixture.componentRef.setInput('id', id);
    http = TestBed.inject(HttpTestingController);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    http.expectOne('/api/v1/skills').flush(skills);
    if (id) http.expectOne(`/api/v1/posts/${id}`).flush(existing ?? draft);
    await settle();
  }

  function fill(selector: string, value: string): void {
    const field = must(el.querySelector<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>(selector));
    field.value = value;
    field.dispatchEvent(new Event(field instanceof HTMLSelectElement ? 'change' : 'input'));
  }

  function button(text: string): HTMLButtonElement {
    return must(Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === text));
  }

  function must<T>(value: T | null | undefined): T {
    if (value === null || value === undefined) throw new Error('Element not found');
    return value;
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('checks the form before sending anything', async () => {
    await render();
    fill('#post-title', 'Hi');
    button('Save draft').click();
    await settle();

    expect(el.textContent).toContain('Skill is required.');
    expect(el.textContent).toContain('Title must be 5–100 characters.');
    expect(document.activeElement?.id).toBe('post-skill');
  });

  it('creates and publishes a new post, then shows it under your posts', async () => {
    await render();
    fill('#post-skill', 'gardening');
    fill('#post-title', '  Balcony herbs  ');
    fill('#post-body', 'Pots, soil and light.');
    button('Publish').click();
    await settle();

    const create = http.expectOne({ method: 'POST', url: '/api/v1/posts' });
    expect(create.request.body).toEqual({
      kind: 'offer',
      skill: 'gardening',
      title: 'Balcony herbs',
      body: 'Pots, soil and light.',
      sessionMinutes: 60,
      publish: false,
    });
    create.flush({ ...draft, id: 'p9', version: 1, skill: gardening });
    await settle();
    const publish = http.expectOne({ method: 'POST', url: '/api/v1/posts/p9/publish' });
    expect(publish.request.body).toEqual({ version: 1 });
    publish.flush({ ...draft, id: 'p9', version: 2, status: 'published' });
    await settle();

    expect(navigate).toHaveBeenCalledWith(['/board/mine'], { queryParams: { saved: 'p9' } });
  });

  it('sends the version it loaded and offers a reload when the post changed elsewhere', async () => {
    await render('p1');
    expect(el.querySelector<HTMLInputElement>('#post-title')?.value).toBe('React pairing');
    fill('#post-title', 'React pairing, updated');
    button('Save changes').click();
    await settle();

    const edit = http.expectOne({ method: 'PUT', url: '/api/v1/posts/p1' });
    expect(edit.request.body.version).toBe(3);
    edit.flush({ code: 'post.stale_version', message: 'This post changed since you loaded it.' }, { status: 409, statusText: 'Conflict' });
    await settle();
    expect(el.querySelector('#editor-error')?.textContent).toContain('changed since you loaded it');

    button('Load the latest version').click();
    http.expectOne('/api/v1/posts/p1').flush({ ...draft, title: 'Edited in another tab', version: 4 });
    await settle();
    expect(el.querySelector<HTMLInputElement>('#post-title')?.value).toBe('Edited in another tab');
    expect(el.querySelector('#editor-error')).toBeNull();
  });

  it('shows API validation errors next to the field', async () => {
    await render('p1');
    button('Save changes').click();
    await settle();
    http
      .expectOne({ method: 'PUT', url: '/api/v1/posts/p1' })
      .flush({ code: 'post.skill_unknown', message: 'That skill is not in the catalog.' }, { status: 422, statusText: 'Unprocessable' });
    await settle();

    expect(el.querySelector('#post-skill-error')?.textContent).toContain('not in the catalog');
  });

  it('explains how to publish when the profile is hidden', async () => {
    await render('p1');
    button('Save and publish').click();
    await settle();
    http.expectOne({ method: 'PUT', url: '/api/v1/posts/p1' }).flush({ ...draft, version: 4 });
    await settle();
    http
      .expectOne({ method: 'POST', url: '/api/v1/posts/p1/publish' })
      .flush({ code: 'post.profile_hidden', message: 'Your profile is hidden.' }, { status: 409, statusText: 'Conflict' });
    await settle();

    expect(el.querySelector('#editor-error a')?.getAttribute('href')).toBe('/profile');
    expect(navigate).not.toHaveBeenCalled();
  });

  it('refuses to edit archived posts', async () => {
    await render('p1', { ...draft, status: 'archived', archivedAt: '2026-12-02T10:00:00Z' });
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('Archived posts cannot be edited.');
    expect(el.querySelector('form')).toBeNull();
  });
});
