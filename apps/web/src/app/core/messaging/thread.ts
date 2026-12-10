import type { ChatMessage } from './conversations.api';
import { MESSAGE_MAX_LENGTH } from './conversations.api';

/** A message the server confirmed. */
export interface ConfirmedEntry {
  readonly kind: 'confirmed';
  readonly message: ChatMessage;
}

/** A message typed here that the server has not confirmed yet. */
export interface PendingEntry {
  readonly kind: 'pending';
  readonly clientMessageId: string;
  readonly body: string;
  readonly state: 'sending' | 'failed';
  readonly error: string | null;
}

export type ThreadEntry = ConfirmedEntry | PendingEntry;

/**
 * Adds stored messages to a thread. Notices can repeat (reconnects, outbox
 * retries, replays) and arrive out of order, so messages are deduped by id,
 * a confirmed copy of one of our pending messages replaces it (same delivery
 * id from the same sender), and confirmed messages are kept in sequence order
 * with pending ones after them.
 */
export function mergeMessages(entries: readonly ThreadEntry[], incoming: readonly ChatMessage[], meId: string | undefined): ThreadEntry[] {
  const byId = new Map<string, ChatMessage>();
  const pending: PendingEntry[] = [];
  for (const entry of entries) {
    if (entry.kind === 'confirmed') {
      byId.set(entry.message.id, entry.message);
    } else {
      pending.push(entry);
    }
  }
  for (const message of incoming) {
    byId.set(message.id, message);
  }

  const confirmedDeliveries = new Set(
    [...byId.values()].filter((message) => message.senderId === meId).map((message) => message.clientMessageId),
  );
  const confirmed = [...byId.values()].sort((a, b) => a.sequence - b.sequence);
  return [
    ...confirmed.map((message): ThreadEntry => ({ kind: 'confirmed', message })),
    ...pending.filter((entry) => !confirmedDeliveries.has(entry.clientMessageId)),
  ];
}

/** Sequence of the newest confirmed message (0 when none): where catch-up starts. */
export function lastConfirmedSequence(entries: readonly ThreadEntry[]): number {
  return entries.reduce((last, entry) => (entry.kind === 'confirmed' ? Math.max(last, entry.message.sequence) : last), 0);
}

/**
 * The newest sequence up to which the loaded messages have no holes (0 when
 * none are loaded): catch-up starts here, so a message whose notice was lost
 * is fetched even when later ones already arrived live.
 */
export function contiguousSequence(entries: readonly ThreadEntry[]): number {
  const loaded = entries.filter((entry): entry is ConfirmedEntry => entry.kind === 'confirmed').map((entry) => entry.message.sequence);
  let last: number | null = null;
  for (const sequence of loaded) {
    if (last !== null && sequence !== last + 1) {
      break;
    }
    last = sequence;
  }
  return last ?? 0;
}

/** Sequence of the oldest loaded message, or null when the thread is empty. */
export function firstConfirmedSequence(entries: readonly ThreadEntry[]): number | null {
  const first = entries.find((entry): entry is ConfirmedEntry => entry.kind === 'confirmed');
  return first ? first.message.sequence : null;
}

/** Whether a live message skipped numbers we never received (a notice was lost). */
export function leavesGap(entries: readonly ThreadEntry[], incoming: ChatMessage): boolean {
  return incoming.sequence > lastConfirmedSequence(entries) + 1;
}

export function withPending(entries: readonly ThreadEntry[], clientMessageId: string, body: string): ThreadEntry[] {
  return [...entries, { kind: 'pending', clientMessageId, body, state: 'sending', error: null }];
}

export function markPending(
  entries: readonly ThreadEntry[],
  clientMessageId: string,
  state: PendingEntry['state'],
  error: string | null = null,
): ThreadEntry[] {
  return entries.map((entry) => (entry.kind === 'pending' && entry.clientMessageId === clientMessageId ? { ...entry, state, error } : entry));
}

export function withoutPending(entries: readonly ThreadEntry[], clientMessageId: string): ThreadEntry[] {
  return entries.filter((entry) => !(entry.kind === 'pending' && entry.clientMessageId === clientMessageId));
}

/** The same checks the API applies, so the composer can explain them before sending. */
export function draftProblem(body: string): string | null {
  const text = body.trim();
  if (!text) {
    return 'Write a message first.';
  }
  if (text.replace(/\r\n?/g, '\n').length > MESSAGE_MAX_LENGTH) {
    return `Keep messages to ${MESSAGE_MAX_LENGTH} characters.`;
  }
  // eslint-disable-next-line no-control-regex
  if (/[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/.test(text)) {
    return 'Control characters are not allowed.';
  }
  return null;
}

/** Words for the API's messaging error codes. */
export function messageProblem(code: string, fallback: string): string {
  switch (code) {
    case 'conversation.closed':
      return 'This exchange was called off, so the conversation is read-only.';
    case 'conversation.unavailable':
      return "You can't send messages in this conversation.";
    case 'conversation.not_found':
      return 'This conversation does not exist or you are not one of its members.';
    case 'conversation.exchange_not_agreed':
      return 'Messages open once the invitation is accepted.';
    case 'message.body_invalid':
      return fallback;
    case 'message.busy':
      return 'The conversation was busy. Try sending again.';
    case 'network.unavailable':
      return 'The server could not be reached. Your message is kept here; try again.';
    default:
      return fallback;
  }
}
