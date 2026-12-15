import type { PostKind, PostStatus, SkillCategory } from './posts.api';
import { POST_KINDS, POST_STATUSES, SKILL_CATEGORIES } from './posts.api';

/**
 * The post rules the API enforces (services/api: Post, PostService), mirrored
 * so people see problems before they submit. The API stays the authority.
 */
export const POST_LIMITS = {
  titleMin: 5,
  titleMax: 100,
  bodyMax: 2000,
  searchMax: 100,
  sessionMinutesMin: 15,
  sessionMinutesMax: 180,
  sessionMinutesStep: 15,
} as const;

/** 15, 30, … 180. */
export const SESSION_MINUTE_OPTIONS: readonly number[] = Array.from(
  { length: POST_LIMITS.sessionMinutesMax / POST_LIMITS.sessionMinutesStep },
  (_, index) => (index + 1) * POST_LIMITS.sessionMinutesStep,
);

export const CATEGORY_LABELS: Readonly<Record<SkillCategory, string>> = {
  languages: 'Languages',
  technology: 'Technology',
  creative: 'Creative',
  home: 'Home',
  career: 'Career',
  wellbeing: 'Wellbeing',
};

export const KIND_LABELS: Readonly<Record<PostKind, string>> = { offer: 'Offer', request: 'Request' };

export const STATUS_LABELS: Readonly<Record<PostStatus, string>> = {
  draft: 'Draft',
  published: 'Published',
  archived: 'Archived',
  hidden: 'Hidden by a moderator',
};

const SLUG = /^[a-z0-9]+(-[a-z0-9]+)*$/;

/** "45 min", "1 h", "1 h 30 min". */
export function formatMinutes(minutes: number): string {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  if (hours === 0) return `${rest} min`;
  return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`;
}

export function parseKind(value: string | null | undefined): PostKind | undefined {
  return POST_KINDS.find((kind) => kind === value);
}

export function parseCategory(value: string | null | undefined): SkillCategory | undefined {
  return SKILL_CATEGORIES.find((category) => category === value);
}

export function parseStatus(value: string | null | undefined): PostStatus | undefined {
  return POST_STATUSES.find((status) => status === value);
}

/** A catalog-shaped slug, or `undefined` so a mangled URL falls back to "any skill". */
export function parseSkillSlug(value: string | null | undefined): string | undefined {
  const slug = value?.trim();
  return slug && slug.length <= 64 && SLUG.test(slug) ? slug : undefined;
}

/** Search text as the API accepts it: trimmed, at most 100 characters, or `undefined`. */
export function parseSearchText(value: string | null | undefined): string | undefined {
  const text = value?.trim();
  return text ? text.slice(0, POST_LIMITS.searchMax) : undefined;
}

/** Which editor field an API error code belongs to, so the message shows next to it. */
export function postFieldForCode(code: string): 'kind' | 'skill' | 'title' | 'body' | 'sessionMinutes' | null {
  switch (code) {
    case 'post.kind_invalid':
      return 'kind';
    case 'post.skill_required':
    case 'post.skill_unknown':
      return 'skill';
    case 'post.title_length':
    case 'post.title_invalid':
      return 'title';
    case 'post.body_length':
    case 'post.body_invalid':
      return 'body';
    case 'post.session_minutes_invalid':
      return 'sessionMinutes';
    default:
      return null;
  }
}
