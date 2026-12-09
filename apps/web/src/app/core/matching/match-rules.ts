import type { PostKind } from '../posts/posts.api';
import type { Match, MatchComponents, MatchFeedbackReason, MatchReason } from './matches.api';

/** Mirrors `MatchService` limits; the API still decides. */
export const MATCH_LIMITS = { default: 10, max: 20 } as const;

function list(values: readonly string[]): string {
  if (values.length <= 1) {
    return values.join('');
  }
  return `${values.slice(0, -1).join(', ')} and ${values[values.length - 1]}`;
}

function languageName(tag: string): string {
  try {
    return new Intl.DisplayNames(['en'], { type: 'language' }).of(tag) ?? tag;
  } catch {
    return tag;
  }
}

/**
 * One reason in plain words, from the point of view of the member reading it.
 * `theirKind` is the kind of the matched post (an offer when the reader asked
 * for help). Unknown codes fall back to a neutral sentence rather than failing.
 */
export function reasonText(reason: MatchReason, theirKind: PostKind): string {
  switch (reason.code) {
    case 'same_skill':
      return theirKind === 'offer' ? `Offers ${list(reason.skills)}` : `Asks for ${list(reason.skills)}`;
    case 'related_skill':
      return theirKind === 'offer'
        ? `Offers a related skill: ${list(reason.skills)}`
        : `Asks for a related skill: ${list(reason.skills)}`;
    case 'shared_keywords':
      return `Their post mentions ${list(reason.keywords.map((keyword) => `“${keyword}”`))}`;
    case 'reciprocal_skill':
      return theirKind === 'offer'
        ? `Could learn ${list(reason.skills)} from you in return`
        : `Could teach you in return: ${list(reason.skills)}`;
    case 'availability_overlap':
      return 'Your weekly times overlap in the next two weeks';
    case 'shared_language':
      return `You both speak ${list(reason.languages.map(languageName))}`;
    default:
      return 'Another matching factor';
  }
}

/** A 0–1 score as a whole percentage for display. */
export function scorePercent(score: number): number {
  if (!Number.isFinite(score)) {
    return 0;
  }
  return Math.round(Math.min(Math.max(score, 0), 1) * 100);
}

/** What a 0–1 score means in words; the number alone says little. */
export function scoreLabel(score: number): string {
  const percent = scorePercent(score);
  if (percent >= 70) {
    return 'Strong match';
  }
  if (percent >= 40) {
    return 'Good match';
  }
  return 'Possible match';
}

/** Friendly texts for the API's matching errors. */
export function matchProblem(code: string, message: string): string {
  switch (code) {
    case 'matches.post_not_found':
      return 'That post is not one of yours, or it no longer exists. Pick one of your published posts below.';
    case 'matches.post_not_published':
      return 'Matches are found for published posts. Publish this post from “Your posts” first.';
    default:
      return message;
  }
}

/** One line of the score breakdown in the compare drawer. */
export interface ScoreRow {
  readonly key: keyof MatchComponents;
  readonly label: string;
  /** The component for this match, 0–1. */
  readonly value: number;
  /** Its weight in the ranking formula, 0–1. */
  readonly weight: number;
  /** weight × value: how much of the 0–1 score this factor adds. */
  readonly adds: number;
}

const COMPONENT_LABELS: Readonly<Record<keyof MatchComponents, string>> = {
  compatibility: 'Skills and words fit',
  reciprocal: 'You could help them back',
  availability: 'Weekly times overlap',
};

const COMPONENT_ORDER: readonly (keyof MatchComponents)[] = ['compatibility', 'reciprocal', 'availability'];

/**
 * The formula behind a score, factor by factor: the rows' `adds` sum to the
 * score (up to the API's four-decimal rounding).
 */
export function scoreRows(components: MatchComponents, weights: MatchComponents): readonly ScoreRow[] {
  return COMPONENT_ORDER.map((key) => {
    const value = Number.isFinite(components[key]) ? Math.min(Math.max(components[key], 0), 1) : 0;
    const weight = weights[key];
    return { key, label: COMPONENT_LABELS[key], value, weight, adds: Math.round(weight * value * 10000) / 10000 };
  });
}

/** True when an AI model (text embeddings) took part in scoring this suggestion. */
export function isAiAssisted(match: Pick<Match, 'similaritySource'>): boolean {
  return match.similaritySource === 'embedding';
}

/** How the two post texts were compared, in words, naming the model when one was used. */
export function similarityText(match: Pick<Match, 'similaritySource'>, embeddingModel: string): string {
  return isAiAssisted(match)
    ? `AI-assisted: the two post texts were compared by meaning with the model ${embeddingModel}. Eligibility was decided by the rules above, never by the model.`
    : 'No AI used: the two post texts were compared by the words they share.';
}

export const FEEDBACK_REASON_LABELS: Readonly<Record<MatchFeedbackReason, string>> = {
  wrong_skill: 'Not the skill I need',
  wrong_level: 'Wrong level for me',
  times_dont_fit: 'Our times don’t fit',
  already_in_touch: 'We’re already in touch',
  other: 'Something else',
};

/** Friendly texts for the feedback endpoint's errors. */
export function feedbackProblem(code: string, message: string): string {
  switch (code) {
    case 'matches.candidate_not_found':
      return 'This suggestion is no longer available. Reload the page to see the current matches.';
    case 'matches.post_not_found':
    case 'matches.post_not_published':
      return matchProblem(code, message);
    default:
      return message;
  }
}
