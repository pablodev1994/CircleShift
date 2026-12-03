import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';

import type { Post, Skill } from '../../core/posts/posts.api';
import { PostBoard } from './post-board';

const bikeRepair: Skill = { id: 's2', slug: 'bike-repair', name: 'Bike repair', category: 'home' };
const skills: Skill[] = [
  { id: 's1', slug: 'english-conversation', name: 'English conversation', category: 'languages' },
  bikeRepair,
  { id: 's3', slug: 'gardening', name: 'Gardening', category: 'home' },
];

function post(id: string, title: string, kind: 'offer' | 'request' = 'offer'): Post {
  return {
    id,
    kind,
    status: 'published',
    title,
    body: 'Details',
    sessionMinutes: 90,
    version: 2,
    author: { id: 'a1', displayName: 'Jonas W.' },
    skill: bikeRepair,
    createdAt: '2026-12-01T10:00:00Z',
    updatedAt: '2026-12-01T10:00:00Z',
    publishedAt: '2026-12-01T10:00:00Z',
    archivedAt: null,
  };
}

describe('PostBoard', () => {
  let fixture: ComponentFixture<PostBoard>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }

  async function render(params: Record<string, string> = {}): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [PostBoard],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    fixture = TestBed.createComponent(PostBoard);
    // The router binds every query-string input, set or not.
    for (const key of ['kind', 'category', 'skill', 'q']) {
      fixture.componentRef.setInput(key, params[key]);
    }
    http = TestBed.inject(HttpTestingController);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    http.expectOne('/api/v1/skills').flush(skills);
    await settle();
  }

  function must<T>(value: T | null | undefined): T {
    if (value === null || value === undefined) throw new Error('Element not found');
    return value;
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('loads with the URL filters, dropping values the API would refuse', async () => {
    await render({ kind: 'request', category: 'Home', skill: 'bike-repair', q: '  chain  ' });

    const request = http.expectOne((r) => r.url === '/api/v1/posts');
    expect(request.request.params.get('kind')).toBe('request');
    expect(request.request.params.has('category')).toBeFalse();
    expect(request.request.params.get('skill')).toBe('bike-repair');
    expect(request.request.params.get('q')).toBe('chain');
    request.flush({ items: [post('p1', 'Fix a slipping chain', 'request')], limit: 20, nextCursor: null });
    await settle();

    expect(el.querySelector('h2')?.textContent).toContain('Fix a slipping chain');
    expect(el.querySelector('.post-kind')?.textContent).toContain('Request');
    expect(el.textContent).toContain('1 h 30 min');
    expect(el.querySelector('#board-status')?.textContent).toContain('Showing 1 post');
  });

  it('shows an empty state and limits the skill list to the chosen category', async () => {
    await render();
    http.expectOne((r) => r.url === '/api/v1/posts').flush({ items: [], limit: 20, nextCursor: null });
    await settle();
    expect(el.querySelector('#board-status')?.textContent).toContain('No posts match');

    const category = must(el.querySelector<HTMLSelectElement>('#board-category'));
    category.value = 'home';
    category.dispatchEvent(new Event('change'));
    await settle();

    const options = Array.from(el.querySelectorAll<HTMLOptionElement>('#board-skill option')).map((o) => o.value);
    expect(options).toEqual(['', 'bike-repair', 'gardening']);
  });

  it('puts the filters in the URL when searching', async () => {
    await render();
    http.expectOne((r) => r.url === '/api/v1/posts').flush({ items: [], limit: 20, nextCursor: null });
    await settle();
    const navigate = spyOn(TestBed.inject(Router), 'navigate').and.resolveTo(true);

    const kind = must(el.querySelector<HTMLSelectElement>('#board-kind'));
    kind.value = 'offer';
    kind.dispatchEvent(new Event('change'));
    const words = must(el.querySelector<HTMLInputElement>('#board-q'));
    words.value = ' 50% off ';
    words.dispatchEvent(new Event('input'));
    must(el.querySelector<HTMLFormElement>('form')).dispatchEvent(new Event('submit'));

    expect(navigate).toHaveBeenCalledWith([], {
      queryParams: { kind: 'offer', category: null, skill: null, q: '50% off' },
    });
  });

  it('appends the next page from the cursor', async () => {
    await render();
    http
      .expectOne((r) => r.url === '/api/v1/posts')
      .flush({ items: [post('p1', 'First post')], limit: 20, nextCursor: 'abc' });
    await settle();

    const more = must(Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.includes('Show more')));
    more.click();
    const next = http.expectOne((r) => r.url === '/api/v1/posts' && r.params.get('cursor') === 'abc');
    next.flush({ items: [post('p2', 'Second post')], limit: 20, nextCursor: null });
    await settle();

    expect(Array.from(el.querySelectorAll('h2')).map((h) => h.textContent?.trim())).toEqual(['First post', 'Second post']);
    expect(el.textContent).not.toContain('Show more');
  });

  it('offers a retry when loading fails', async () => {
    await render();
    http.expectOne((r) => r.url === '/api/v1/posts').flush({ code: 'posts.cursor_invalid', message: 'Start again.' }, { status: 422, statusText: 'Unprocessable' });
    await settle();
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('Start again.');

    must(Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.includes('Try again'))).click();
    http.expectOne((r) => r.url === '/api/v1/posts').flush({ items: [], limit: 20, nextCursor: null });
    await settle();
    expect(el.querySelector('[role="alert"]')).toBeNull();
  });
});
