import type { Disposition, ReportReason, Suggestion } from './moderation.api';

export const REASON_LABELS: Readonly<Record<ReportReason | 'no_violation', string>> = {
  harassment: 'Harassment or threats',
  hate_speech: 'Hate speech',
  sexual_content: 'Sexual content',
  contact_sharing: 'Asking for or sharing contact details',
  paid_service: 'Money or paid services',
  spam: 'Spam or unrelated links',
  minor_safety: 'Involves minors',
  other: 'Something else',
  no_violation: 'No rule broken',
};

export const DISPOSITION_LABELS: Readonly<Record<Disposition, string>> = {
  no_action: 'No action',
  warning: 'Warning',
  content_hidden: 'Content hidden',
};

export const NOTE_MAX_LENGTH = 1000;
export const REPORT_NOTE_MAX_LENGTH = 500;
export const APPEAL_MIN_LENGTH = 10;
export const APPEAL_MAX_LENGTH = 1000;

export function reasonLabel(reason: string): string {
  return (REASON_LABELS as Readonly<Record<string, string>>)[reason] ?? reason;
}

/** A piece of evidence text; `labels` lists the suggestions that cover it (empty for plain text). */
export interface EvidenceSegment {
  readonly text: string;
  readonly labels: readonly string[];
  readonly suggestionIds: readonly string[];
}

/**
 * Cuts the evidence into segments at every suggestion boundary, so
 * overlapping spans (a rule and the model pointing at the same words) become
 * one highlighted segment carrying both labels. Spans outside the text are ignored.
 */
export function evidenceSegments(evidence: string, suggestions: readonly Suggestion[]): readonly EvidenceSegment[] {
  const spans = suggestions.filter(
    (suggestion) => suggestion.start >= 0 && suggestion.length > 0 && suggestion.start + suggestion.length <= evidence.length,
  );
  const cuts = new Set<number>([0, evidence.length]);
  for (const span of spans) {
    cuts.add(span.start);
    cuts.add(span.start + span.length);
  }
  const points = [...cuts].sort((a, b) => a - b);
  const segments: EvidenceSegment[] = [];
  for (const [index, from] of points.slice(0, -1).entries()) {
    const to = points[index + 1] ?? evidence.length;
    const covering = spans.filter((span) => span.start <= from && span.start + span.length >= to);
    segments.push({
      text: evidence.slice(from, to),
      labels: [...new Set(covering.map((span) => span.label))].sort(),
      suggestionIds: covering.map((span) => span.id),
    });
  }
  return segments;
}

/** "Rule match" for deterministic rules, otherwise the model's confidence as a percentage. */
export function suggestionStrength(suggestion: Suggestion): string {
  return suggestion.confidence === null ? 'rule match' : `${Math.round(suggestion.confidence * 100)}% model confidence`;
}

/** The reasons a moderator may cite for an outcome: "no rule broken" only with no action. */
export function reasonsFor(disposition: Disposition): readonly string[] {
  return disposition === 'no_action'
    ? ['no_violation']
    : ['harassment', 'hate_speech', 'sexual_content', 'contact_sharing', 'paid_service', 'spam', 'minor_safety', 'other'];
}
