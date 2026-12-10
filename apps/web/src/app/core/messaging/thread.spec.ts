import type { ChatMessage } from './conversations.api';
import {
  contiguousSequence,
  draftProblem,
  firstConfirmedSequence,
  lastConfirmedSequence,
  leavesGap,
  markPending,
  mergeMessages,
  messageProblem,
  withPending,
  withoutPending,
} from './thread';

function message(sequence: number, senderId = 'ana', clientMessageId = `c${sequence}`): ChatMessage {
  return {
    id: `m${sequence}`,
    conversationId: 'conv',
    sequence,
    senderId,
    clientMessageId,
    body: `Message ${sequence}`,
    createdAt: '2026-12-10T18:00:00+00:00',
  };
}

const sequences = (entries: ReturnType<typeof mergeMessages>) =>
  entries.map((entry) => (entry.kind === 'confirmed' ? entry.message.sequence : `pending:${entry.clientMessageId}`));

describe('thread merging', () => {
  it('keeps confirmed messages in sequence order whatever order they arrive in', () => {
    const merged = mergeMessages([], [message(3), message(1), message(2)], 'me');
    expect(sequences(merged)).toEqual([1, 2, 3]);
  });

  it('drops repeated notices of the same message (reconnects, outbox retries, replays)', () => {
    let entries = mergeMessages([], [message(1), message(2)], 'me');
    entries = mergeMessages(entries, [message(2), message(2), message(1)], 'me');
    expect(sequences(entries)).toEqual([1, 2]);
  });

  it('replaces our pending message with its confirmed copy, matched by delivery id', () => {
    let entries = mergeMessages([], [message(1)], 'me');
    entries = withPending(entries, 'mine-1', 'On my way');
    entries = withPending(entries, 'mine-2', 'Running late');
    expect(sequences(entries)).toEqual([1, 'pending:mine-1', 'pending:mine-2']);

    entries = mergeMessages(entries, [message(2, 'me', 'mine-1')], 'me');
    expect(sequences(entries)).toEqual([1, 2, 'pending:mine-2']);
  });

  it('does not confuse another member who picked the same delivery id', () => {
    let entries = withPending([], 'same-id', 'Mine');
    entries = mergeMessages(entries, [message(1, 'ana', 'same-id')], 'me');
    expect(sequences(entries)).toEqual([1, 'pending:same-id']);
  });

  it('finds the catch-up cursor and gaps left by lost notices', () => {
    const entries = mergeMessages(withPending([], 'p', 'x'), [message(4), message(5)], 'me');
    expect(lastConfirmedSequence(entries)).toBe(5);
    expect(firstConfirmedSequence(entries)).toBe(4);
    expect(leavesGap(entries, message(6))).toBeFalse();
    expect(leavesGap(entries, message(8))).toBeTrue();
    expect(lastConfirmedSequence([])).toBe(0);
    expect(contiguousSequence(entries)).toBe(5);
    expect(contiguousSequence(mergeMessages(entries, [message(7), message(9)], 'me'))).toBe(5);
    expect(contiguousSequence([])).toBe(0);
    expect(firstConfirmedSequence([])).toBeNull();
  });

  it('marks, retries and discards pending messages', () => {
    let entries = withPending([], 'p1', 'Hello');
    entries = markPending(entries, 'p1', 'failed', 'Not reachable');
    expect(entries[0]).toEqual({ kind: 'pending', clientMessageId: 'p1', body: 'Hello', state: 'failed', error: 'Not reachable' });
    entries = markPending(entries, 'p1', 'sending');
    expect(entries[0]).toEqual(jasmine.objectContaining({ state: 'sending', error: null }));
    expect(withoutPending(entries, 'p1')).toEqual([]);
  });
});

describe('draft checks', () => {
  it('mirrors the API rules', () => {
    expect(draftProblem('  ')).toBe('Write a message first.');
    expect(draftProblem('a'.repeat(2000))).toBeNull();
    expect(draftProblem('a'.repeat(2001))).toContain('2000');
    expect(draftProblem('bell\u0007')).toBe('Control characters are not allowed.');
    expect(draftProblem('line one\nline\ttwo')).toBeNull();
    // Windows line endings count as one character each, as on the server.
    expect(draftProblem('a'.repeat(1000) + '\r\n' + 'a'.repeat(999))).toBeNull();
  });

  it('explains API refusals in words', () => {
    expect(messageProblem('conversation.closed', 'x')).toContain('read-only');
    expect(messageProblem('message.body_invalid', 'Keep messages to 2000 characters.')).toBe('Keep messages to 2000 characters.');
    expect(messageProblem('something.else', 'Fallback')).toBe('Fallback');
  });
});
