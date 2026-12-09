import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import type { MatchResults } from '../../core/matching/matches.api';
import type { Post } from '../../core/posts/posts.api';
import { MatchList } from './match-list';

function post(id: string, kind: Post['kind'], title: string, author = 'me'): Post {
  return {
    id,
    kind,
    status: 'published',
    title,
    body: '',
    sessionMinutes: 60,
    version: 2,
    author: { id: author, displayName: author === 'me' ? 'Me' : 'Tomás R.' },
    skill: { id: 's1', slug: 'portrait-photography', name: 'Portrait photography', category: 'creative' },
    createdAt: '2027-03-20T10:00:00Z',
    updatedAt: '2027-03-20T10:00:00Z',
    publishedAt: '2027-03-20T10:00:00Z',
    archivedAt: null,
  };
}

const mine = post('mine', 'request', 'Portrait lighting for my studio');

const results: MatchResults = {
  post: mine,
  modelVersion: 'keyword-v1',
  weights: { compatibility: 0.55, reciprocal: 0.25, availability: 0.2 },
  disclaimer: 'Suggested match, availability not yet confirmed',
  eligible: 2,
  items: [
    {
      post: post('best', 'offer', 'Studio portrait lighting', 'tomas'),
      score: 0.8836,
      components: { compatibility: 0.88, reciprocal: 1, availability: 1 },
      reasons: [
        { code: 'same_skill', skills: ['Portrait photography'], keywords: [], languages: [] },
        { code: 'reciprocal_skill', skills: ['Spreadsheets'], keywords: [], languages: [] },
      ],
    },
    {
      post: post('plain', 'offer', 'Wedding photographs', 'ana'),
      score: 0.33,
      components: { compatibility: 0.6, reciprocal: 0, availability: 0 },
      reasons: [{ code: 'same_skill', skills: ['Portrait photography'], keywords: [], languages: [] }],
    },
  ],
};

describe('MatchList', () => {
  let fixture: ComponentFixture<MatchList>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }

  async function open(postId: string | undefined): Promise<void> {
    fixture.componentRef.setInput('post', postId);
    fixture.detectChanges();
    await settle();
  }

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [MatchList],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    fixture = TestBed.createComponent(MatchList);
    http = TestBed.inject(HttpTestingController);
    el = fixture.nativeElement as HTMLElement;
  });

  afterEach(() => http.verify());

  it('shows ranked match cards with reasons in words and an invitation button', async () => {
    await open('mine');
    http.expectOne((request) => request.url === '/api/v1/matches' && request.params.get('postId') === 'mine').flush(results);
    await settle();

    const cards = Array.from(el.querySelectorAll('article'));
    const [first, second] = cards;
    if (!first || !second) throw new Error('Expected two match cards');
    expect(cards.map((card) => card.querySelector('h2')?.textContent?.trim())).toEqual(['Studio portrait lighting', 'Wedding photographs']);
    expect(first.textContent).toContain('Strong match');
    expect(first.querySelector('meter')?.getAttribute('aria-label')).toBe('Match score 88 out of 100');
    expect(Array.from(first.querySelectorAll('[data-reason]')).map((item) => item.textContent?.trim())).toEqual([
      'Offers Portrait photography',
      'Could learn Spreadsheets from you in return',
    ]);
    expect(second.textContent).toContain('Possible match');
    expect(first.textContent).toContain('Ask for a session');
    expect(el.textContent).toContain('Suggested match, availability not yet confirmed');
    expect(el.textContent).toContain('2 matches, best first.');
    expect(el.textContent).toContain('Ranking version: keyword-v1');
  });

  it('explains what to do when nothing matches', async () => {
    await open('mine');
    http.expectOne((request) => request.url === '/api/v1/matches').flush({ ...results, eligible: 0, items: [] });
    await settle();

    expect(el.querySelectorAll('article').length).toBe(0);
    expect(el.textContent).toContain('No matches yet');
    expect(el.textContent).toContain('Nobody has published an offer in Creative');
    expect(el.querySelector('a[href="/availability"]')).not.toBeNull();
  });

  it('lists published posts to choose from without a post', async () => {
    await open(undefined);
    const request = http.expectOne((r) => r.url === '/api/v1/posts/mine');
    expect(request.request.params.get('status')).toBe('published');
    request.flush({ items: [mine], total: 1, limit: 50, offset: 0 });
    await settle();

    const link = el.querySelector<HTMLAnchorElement>('a[href="/matches?post=mine"]');
    expect(link?.textContent).toContain('Find matches');
  });

  it('falls back to the picker for a draft with the reason', async () => {
    await open('draft');
    http
      .expectOne((request) => request.url === '/api/v1/matches')
      .flush({ code: 'matches.post_not_published', message: 'Publish first.' }, { status: 409, statusText: 'Conflict' });
    await settle();
    http.expectOne((r) => r.url === '/api/v1/posts/mine').flush({ items: [], total: 0, limit: 50, offset: 0 });
    await settle();

    expect(el.querySelector('[role="alert"]')?.textContent).toContain('Publish this post from “Your posts” first.');
    expect(el.textContent).toContain('Publish your first post');
  });
});
