import type { Suggestion } from './moderation.api';
import { evidenceSegments, reasonLabel, reasonsFor, suggestionStrength } from './moderation-rules';

function suggestion(id: string, label: string, start: number, length: number, confidence: number | null = null): Suggestion {
  return { id, source: confidence === null ? 'rules-v1' : 'mock-keyword-v1', label, confidence, start, length };
}

describe('moderation rules', () => {
  it('splits evidence at suggestion boundaries and merges overlapping labels', () => {
    const text = 'Paid lessons, mail a@b.org';
    const segments = evidenceSegments(text, [
      suggestion('1', 'paid_service', 0, 12, 0.64),
      suggestion('2', 'contact_sharing', 19, 7),
      suggestion('3', 'spam', 5, 7, 0.5),
    ]);

    expect(segments.map((segment) => segment.text)).toEqual(['Paid ', 'lessons', ', mail ', 'a@b.org']);
    expect(segments.map((segment) => segment.labels)).toEqual([['paid_service'], ['paid_service', 'spam'], [], ['contact_sharing']]);
    expect(segments.map((segment) => segment.text).join('')).toBe(text);
  });

  it('ignores spans outside the text', () => {
    const segments = evidenceSegments('short', [suggestion('1', 'spam', 3, 10), suggestion('2', 'spam', -1, 2)]);

    expect(segments).toEqual([{ text: 'short', labels: [], suggestionIds: [] }]);
  });

  it('keeps surrogate pairs intact when spans come from UTF-16 offsets', () => {
    const text = '😀 call 600111222';
    const segments = evidenceSegments(text, [suggestion('1', 'contact_sharing', 8, 9)]);

    expect(segments.map((segment) => segment.text)).toEqual(['😀 call ', '600111222']);
  });

  it('describes strength and reasons', () => {
    expect(suggestionStrength(suggestion('1', 'spam', 0, 1))).toBe('rule match');
    expect(suggestionStrength(suggestion('1', 'spam', 0, 1, 0.823))).toBe('82% model confidence');
    expect(reasonsFor('no_action')).toEqual(['no_violation']);
    expect(reasonsFor('warning')).not.toContain('no_violation');
    expect(reasonLabel('paid_service')).toBe('Money or paid services');
    expect(reasonLabel('unknown_code')).toBe('unknown_code');
  });
});
