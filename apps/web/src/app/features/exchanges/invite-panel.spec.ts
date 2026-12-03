import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import type { Post } from '../../core/posts/posts.api';
import { InvitePanel } from './invite-panel';

const post: Post = {
  id: 'p1',
  kind: 'offer',
  status: 'published',
  title: 'Portrait lighting basics',
  body: '',
  sessionMinutes: 60,
  version: 2,
  author: { id: 'tomas', displayName: 'Tomás R.' },
  skill: { id: 's1', slug: 'photography', name: 'Photography', category: 'creative' },
  createdAt: '2027-03-20T10:00:00Z',
  updatedAt: '2027-03-20T10:00:00Z',
  publishedAt: '2027-03-20T10:00:00Z',
  archivedAt: null,
};

describe('InvitePanel', () => {
  let fixture: ComponentFixture<InvitePanel>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [InvitePanel],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    fixture = TestBed.createComponent(InvitePanel);
    fixture.componentRef.setInput('post', post);
    http = TestBed.inject(HttpTestingController);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    await settle();
  });

  afterEach(() => {
    http.verify();
    el.remove();
  });

  function button(text: string): HTMLButtonElement {
    const found = Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim().startsWith(text));
    if (!found) throw new Error(`No button ${text}`);
    return found;
  }

  async function openAndType(message: string): Promise<void> {
    button('Ask for a session').click();
    await settle();
    const field = el.querySelector<HTMLTextAreaElement>('textarea');
    if (!field) throw new Error('No message field');
    field.value = message;
    field.dispatchEvent(new Event('input'));
    await settle();
  }

  it('sends the post id and trimmed message, then links to the invitation', async () => {
    await openAndType('  Window light, please  ');
    expect(el.textContent).toContain('476 characters left');
    button('Send invitation').click();
    const request = http.expectOne('/api/v1/exchanges');
    expect(request.request.body).toEqual({ postId: 'p1', message: 'Window light, please' });
    request.flush({ id: 'x9', expiresAt: '2027-03-27T10:00:00Z' });
    await settle();
    expect(el.textContent).toContain('Invitation sent to Tomás R.');
    expect(el.querySelector('a')?.getAttribute('href')).toBe('/exchanges/x9');
  });

  it('explains a duplicate invitation (409) and links to sent exchanges', async () => {
    await openAndType('');
    button('Send invitation').click();
    const request = http.expectOne('/api/v1/exchanges');
    expect(request.request.body).toEqual({ postId: 'p1', message: null });
    request.flush(
      { code: 'exchange.already_open', message: 'You already have an open invitation for this post.' },
      { status: 409, statusText: 'Conflict' },
    );
    await settle();
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('You can find it under Sent exchanges');
    expect(el.querySelector('[role="alert"] a')?.getAttribute('href')).toBe('/exchanges?role=sent');
  });

  it('shows the API message when the author is no longer reachable', async () => {
    await openAndType('Hi');
    button('Send invitation').click();
    http.expectOne('/api/v1/exchanges').flush(
      { code: 'exchange.post_not_found', message: 'No published post with this id.' },
      { status: 404, statusText: 'Not Found' },
    );
    await settle();
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('No published post with this id.');
  });
});
