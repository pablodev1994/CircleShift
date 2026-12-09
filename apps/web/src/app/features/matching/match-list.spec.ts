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
  modelVersion: 'semantic-v1+mock-hash-v1@256',
  embeddingModel: 'mock-hash-v1@256',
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
      similaritySource: 'embedding',
      feedback: null,
    },
    {
      post: post('plain', 'offer', 'Wedding photographs', 'ana'),
      score: 0.33,
      components: { compatibility: 0.6, reciprocal: 0, availability: 0 },
      reasons: [{ code: 'same_skill', skills: ['Portrait photography'], keywords: [], languages: [] }],
      similaritySource: 'keyword',
      feedback: { verdict: 'not_relevant', reason: 'wrong_level' },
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
    expect(el.textContent).toContain('Ranking version: semantic-v1+mock-hash-v1@256');
  });

  async function openResults(): Promise<void> {
    await open('mine');
    http.expectOne((request) => request.url === '/api/v1/matches').flush(results);
    await settle();
  }

  function cardsOf(): HTMLElement[] {
    return Array.from(el.querySelectorAll<HTMLElement>('article'));
  }

  function button(card: HTMLElement | undefined, selector: string): HTMLButtonElement {
    const found = card?.querySelector<HTMLButtonElement>(selector);
    if (!found) throw new Error(`Missing ${selector}`);
    return found;
  }

  it('labels AI-assisted suggestions only', async () => {
    await openResults();
    const [first, second] = cardsOf();
    expect(first?.querySelector('[data-ai-label]')?.textContent?.trim()).toBe('AI-assisted suggestion');
    expect(second?.querySelector('[data-ai-label]')).toBeNull();
  });

  it('opens a compare drawer with both posts and the score factor by factor', async () => {
    await openResults();
    button(cardsOf()[0], 'button[aria-label="Compare with Studio portrait lighting"]').click();
    await settle();

    const dialog = el.querySelector<HTMLDialogElement>('dialog.drawer');
    expect(dialog?.open).toBeTrue();
    expect(dialog?.querySelector('h2')?.textContent).toContain('Compare with “Studio portrait lighting”');
    const sides = Array.from(dialog?.querySelectorAll('.compare-post') ?? []).map((side) => side.getAttribute('aria-label'));
    expect(sides).toEqual(['Your post', 'Their post']);
    expect(dialog?.textContent).toContain('Portrait lighting for my studio');
    const rows = Array.from(dialog?.querySelectorAll('tbody tr') ?? []).map((row) =>
      Array.from(row.children).map((cell) => cell.textContent?.trim()),
    );
    expect(rows).toEqual([
      ['Skills and words fit', '88%', '55%', '48.4'],
      ['You could help them back', '100%', '25%', '25.0'],
      ['Weekly times overlap', '100%', '20%', '20.0'],
    ]);
    expect(dialog?.querySelector('tfoot')?.textContent).toContain('88.4 / 100');
    expect(dialog?.querySelector('[data-similarity]')?.textContent).toContain('AI-assisted');
    expect(dialog?.querySelector('[data-similarity]')?.textContent).toContain('mock-hash-v1@256');

    button(dialog ?? undefined, '.drawer-heading button').click();
    await settle();
    expect(dialog?.open).toBeFalse();
    expect(dialog?.querySelector('h2')).toBeNull();
  });

  it('says when no AI was used in the drawer', async () => {
    await openResults();
    button(cardsOf()[1], 'button[aria-label="Compare with Wedding photographs"]').click();
    await settle();
    expect(el.querySelector('[data-similarity]')?.textContent).toContain('No AI used');
    el.querySelector<HTMLDialogElement>('dialog.drawer')?.close();
  });

  it('records, changes and withdraws ranking feedback without reloading the list', async () => {
    await openResults();
    const [first, second] = cardsOf();

    // Feedback the API already had is shown pressed, with its reason.
    expect(button(second, '[data-verdict="not_relevant"]').getAttribute('aria-pressed')).toBe('true');
    expect(second?.querySelector('select')?.value).toBe('wrong_level');
    expect(button(first, '[data-verdict="helpful"]').getAttribute('aria-pressed')).toBe('false');

    button(first, '[data-verdict="helpful"]').click();
    const put = http.expectOne('/api/v1/matches/mine/feedback/best');
    expect(put.request.method).toBe('PUT');
    expect(put.request.body).toEqual({ verdict: 'helpful', reason: null });
    put.flush({ verdict: 'helpful', reason: null, postId: 'mine', candidatePostId: 'best', modelVersion: 'x', score: 0.88, rank: 1, updatedAt: '', changed: true });
    await settle();
    expect(button(first, '[data-verdict="helpful"]').getAttribute('aria-pressed')).toBe('true');
    expect(first?.textContent).toContain('It doesn’t change this list.');

    // Not relevant, then a reason.
    button(first, '[data-verdict="not_relevant"]').click();
    http.expectOne('/api/v1/matches/mine/feedback/best').flush({ verdict: 'not_relevant', reason: null });
    await settle();
    const select = first?.querySelector('select');
    if (!select) throw new Error('Expected a reason select');
    select.value = 'times_dont_fit';
    select.dispatchEvent(new Event('change'));
    const withReason = http.expectOne('/api/v1/matches/mine/feedback/best');
    expect(withReason.request.body).toEqual({ verdict: 'not_relevant', reason: 'times_dont_fit' });
    withReason.flush({ verdict: 'not_relevant', reason: 'times_dont_fit' });
    await settle();

    // Pressing the chosen verdict again withdraws it.
    button(first, '[data-verdict="not_relevant"]').click();
    const del = http.expectOne('/api/v1/matches/mine/feedback/best');
    expect(del.request.method).toBe('DELETE');
    del.flush(null, { status: 204, statusText: 'No Content' });
    await settle();
    expect(button(first, '[data-verdict="not_relevant"]').getAttribute('aria-pressed')).toBe('false');
    expect(first?.querySelector('select')).toBeNull();

    // No new ranking request was made.
    http.expectNone((request) => request.url === '/api/v1/matches');
  });

  it('explains a suggestion that is no longer available', async () => {
    await openResults();
    const first = cardsOf()[0];
    button(first, '[data-verdict="helpful"]').click();
    http
      .expectOne('/api/v1/matches/mine/feedback/best')
      .flush({ code: 'matches.candidate_not_found', message: 'Gone.' }, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(first?.textContent).toContain('This suggestion is no longer available.');
    expect(button(first, '[data-verdict="helpful"]').getAttribute('aria-pressed')).toBe('false');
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
