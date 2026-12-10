import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { HubConnection } from '@microsoft/signalr';
import { HubConnectionState } from '@microsoft/signalr';

import { SessionService } from '../../core/auth/session.service';
import { HUB_CONNECTION_FACTORY } from '../../core/messaging/conversation-hub';
import type { ChatMessage, Conversation } from '../../core/messaging/conversations.api';
import { ConversationThread } from './conversation-thread';

/** Just enough of a SignalR connection to drive the page from the test. */
class FakeHub {
  state = HubConnectionState.Disconnected;
  failStart = false;
  readonly invocations: { method: string; args: unknown[] }[] = [];
  readonly handlers = new Map<string, (payload: unknown) => void>();
  reconnecting?: () => void;
  reconnectedHandler?: () => void;
  closed?: () => void;
  respond: (method: string, args: unknown[]) => Promise<unknown> = () => Promise.resolve(undefined);

  on(name: string, handler: (payload: unknown) => void): void {
    this.handlers.set(name, handler);
  }
  onreconnecting(handler: () => void): void {
    this.reconnecting = handler;
  }
  onreconnected(handler: () => void): void {
    this.reconnectedHandler = handler;
  }
  onclose(handler: () => void): void {
    this.closed = handler;
  }
  start(): Promise<void> {
    if (this.failStart) {
      return Promise.reject(new Error('Failed to complete negotiation'));
    }
    this.state = HubConnectionState.Connected;
    return Promise.resolve();
  }
  stop(): Promise<void> {
    this.state = HubConnectionState.Disconnected;
    return Promise.resolve();
  }
  invoke(method: string, ...args: unknown[]): Promise<unknown> {
    this.invocations.push({ method, args });
    return this.respond(method, args);
  }
  push(message: ChatMessage): void {
    this.handlers.get('MessageCreated')?.(message);
  }
}

const conversation: Conversation = {
  id: 'conv',
  exchangeId: 'x1',
  exchangeStatus: 'accepted',
  acceptsMessages: true,
  others: [{ id: 'ana', displayName: 'Ana P.' }],
  lastSequence: 2,
  lastReadSequence: 1,
  unread: 1,
  createdAt: '2026-12-10T17:00:00+00:00',
  lastMessageAt: '2026-12-10T17:30:00+00:00',
};

function message(sequence: number, senderId = 'ana', clientMessageId = `c${sequence}`, body = `Message ${sequence}`): ChatMessage {
  return { id: `m${sequence}`, conversationId: 'conv', sequence, senderId, clientMessageId, body, createdAt: '2026-12-10T17:30:00+00:00' };
}

describe('ConversationThread', () => {
  let fixture: ComponentFixture<ConversationThread>;
  let http: HttpTestingController;
  let hub: FakeHub;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    for (let i = 0; i < 4; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  const bodies = () => [...el.querySelectorAll('.thread-message .thread-body')].map((node) => node.textContent?.trim());
  const historyRequest = (query: string) =>
    http.expectOne((r) => r.url === '/api/v1/conversations/conv/messages' && r.params.toString() === query);

  async function render(options: { failStart?: boolean; join?: Conversation } = {}): Promise<void> {
    hub = new FakeHub();
    hub.failStart = options.failStart ?? false;
    hub.respond = (method) =>
      method === 'JoinConversation' ? Promise.resolve(options.join ?? conversation) : Promise.resolve(undefined);
    await TestBed.configureTestingModule({
      imports: [ConversationThread],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: HUB_CONNECTION_FACTORY, useValue: () => hub as unknown as HubConnection },
      ],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    const loading = TestBed.inject(SessionService).load();
    http.expectOne('/api/v1/auth/me').flush({ id: 'me', displayName: 'Me', roles: [], permissions: [] });
    await loading;

    fixture = TestBed.createComponent(ConversationThread);
    fixture.componentRef.setInput('id', 'conv');
    el = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    http.expectOne('/api/v1/conversations/conv').flush(conversation);
    historyRequest('limit=50').flush({ items: [message(1), message(2, 'me')], hasMore: false, lastSequence: 2 });
    await settle();
    http.expectOne('/api/v1/conversations/conv/read').flush({ ...conversation, lastReadSequence: 2, unread: 0 });
    await settle();
  }

  afterEach(() => {
    http.verify();
    fixture.destroy();
  });

  it('shows the history, joins the conversation live and reports what was read', async () => {
    await render();
    expect(bodies()).toEqual(['Message 1', 'Message 2']);
    expect(el.querySelector('.thread-message[data-sequence="1"] .thread-meta')?.textContent).toContain('Ana P.');
    expect(el.querySelector('.thread-message[data-sequence="2"] .thread-meta')?.textContent).toContain('You');
    expect(hub.invocations).toEqual([{ method: 'JoinConversation', args: ['conv'] }]);
    expect(el.querySelector('.live-state')?.getAttribute('data-state')).toBe('live');
    expect(el.querySelector('[role="log"]')?.getAttribute('aria-live')).toBe('polite');
  });

  it('shows a sent message as pending until the server confirms it, then once', async () => {
    let confirm!: (value: unknown) => void;
    await render();
    hub.respond = (method) => (method === 'SendMessage' ? new Promise((resolve) => (confirm = resolve)) : Promise.resolve(undefined));

    const box = el.querySelector('textarea') as HTMLTextAreaElement;
    box.value = '  See you Tuesday  ';
    box.dispatchEvent(new Event('input'));
    (el.querySelector('form.composer') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle();

    expect(el.querySelector('.thread-pending')?.textContent).toContain('Sending…');
    const sent = hub.invocations.find((call) => call.method === 'SendMessage');
    const deliveryId = sent?.args[1] as string;
    expect(sent?.args).toEqual(['conv', deliveryId, 'See you Tuesday']);

    // The live notice may arrive before the invocation result: still one message.
    hub.push(message(3, 'me', deliveryId, 'See you Tuesday'));
    confirm({ message: message(3, 'me', deliveryId, 'See you Tuesday'), replayed: false });
    await settle();
    http.expectOne('/api/v1/conversations/conv/read').flush(conversation);

    expect(el.querySelector('.thread-pending')).toBeNull();
    expect(bodies()).toEqual(['Message 1', 'Message 2', 'See you Tuesday']);
  });

  it('keeps a failed message with Retry, which resends the same delivery id', async () => {
    await render();
    let attempts = 0;
    hub.respond = (method) => {
      if (method !== 'SendMessage') return Promise.resolve(undefined);
      attempts++;
      return attempts === 1 ? Promise.reject(new Error('Invocation canceled due to the underlying connection being closed.')) : Promise.resolve(undefined);
    };

    const box = el.querySelector('textarea') as HTMLTextAreaElement;
    box.value = 'Bring the pots';
    box.dispatchEvent(new Event('input'));
    (el.querySelector('form.composer') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle();
    expect(el.querySelector('.thread-pending')?.getAttribute('data-state')).toBe('failed');

    const firstId = hub.invocations.find((call) => call.method === 'SendMessage')?.args[1];
    hub.respond = (method, args) =>
      method === 'SendMessage' ? Promise.resolve({ message: message(3, 'me', args[1] as string, 'Bring the pots'), replayed: true }) : Promise.resolve(undefined);
    const retry = [...el.querySelectorAll('.thread-pending button')].find((button) => button.textContent?.trim() === 'Retry') as HTMLButtonElement;
    retry.click();
    await settle();
    http.expectOne('/api/v1/conversations/conv/read').flush(conversation);

    const calls = hub.invocations.filter((call) => call.method === 'SendMessage');
    expect(calls.length).toBe(2);
    expect(calls[1]?.args[1]).toBe(firstId);
    expect(bodies()).toEqual(['Message 1', 'Message 2', 'Bring the pots']);
  });

  it('refuses an empty draft before sending', async () => {
    await render();
    (el.querySelector('form.composer') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle();
    expect(el.querySelector('#message-error')?.textContent).toContain('Write a message first.');
    expect(hub.invocations.some((call) => call.method === 'SendMessage')).toBeFalse();
  });

  it('joins again after a reconnect and loads what was missed, without repeats', async () => {
    await render();
    hub.reconnecting?.();
    await settle();
    expect(el.querySelector('.live-state')?.textContent).toContain('Reconnecting');

    hub.respond = (method) => (method === 'JoinConversation' ? Promise.resolve({ ...conversation, lastSequence: 5 }) : Promise.resolve(undefined));
    hub.reconnectedHandler?.();
    await settle();
    expect(hub.invocations.filter((call) => call.method === 'JoinConversation').length).toBe(2);
    historyRequest('after=2&limit=50').flush({ items: [message(3), message(4)], hasMore: true, lastSequence: 5 });
    await settle();
    // A live notice for 5 arrives while the catch-up is still paging.
    hub.push(message(5));
    historyRequest('after=4&limit=50').flush({ items: [message(5)], hasMore: false, lastSequence: 5 });
    await settle();
    http.match('/api/v1/conversations/conv/read').forEach((request) => request.flush(conversation));
    await settle();

    expect(bodies()).toEqual(['Message 1', 'Message 2', 'Message 3', 'Message 4', 'Message 5']);
    expect(el.querySelector('.live-state')?.getAttribute('data-state')).toBe('live');
  });

  it('notices a gap in live messages and fills it from history', async () => {
    await render();
    hub.push(message(4));
    await settle();
    // Message 3's notice was lost: catch-up starts after the last message without a hole (2).
    historyRequest('after=2&limit=50').flush({ items: [message(3), message(4)], hasMore: false, lastSequence: 4 });
    await settle();
    http.match('/api/v1/conversations/conv/read').forEach((request) => request.flush(conversation));
    expect(bodies()).toEqual(['Message 1', 'Message 2', 'Message 3', 'Message 4']);
  });

  it('works over HTTP when the live connection cannot start', async () => {
    await render({ failStart: true });
    expect(el.querySelector('.live-state')?.getAttribute('data-state')).toBe('offline');
    expect(hub.invocations).toEqual([]);

    const box = el.querySelector('textarea') as HTMLTextAreaElement;
    box.value = 'Sent without a socket';
    box.dispatchEvent(new Event('input'));
    (el.querySelector('form.composer') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle();
    const request = http.expectOne('/api/v1/conversations/conv/messages');
    expect(request.request.method).toBe('POST');
    const deliveryId = (request.request.body as { clientMessageId: string }).clientMessageId;
    request.flush({ message: message(3, 'me', deliveryId, 'Sent without a socket'), replayed: false });
    await settle();
    http.expectOne('/api/v1/conversations/conv/read').flush(conversation);

    const check = [...el.querySelectorAll('button')].find((button) => button.textContent?.includes('Check for new messages')) as HTMLButtonElement;
    check.click();
    await settle();
    historyRequest('after=3&limit=50').flush({ items: [message(4)], hasMore: false, lastSequence: 4 });
    await settle();
    http.expectOne('/api/v1/conversations/conv/read').flush(conversation);
    expect(bodies()).toEqual(['Message 1', 'Message 2', 'Sent without a socket', 'Message 4']);
  });
});
