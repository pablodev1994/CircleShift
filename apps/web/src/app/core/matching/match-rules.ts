import type { PostKind } from '../posts/posts.api';
import type { MatchReason } from './matches.api';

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
