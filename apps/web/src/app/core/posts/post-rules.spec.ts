import {
  SESSION_MINUTE_OPTIONS,
  formatMinutes,
  parseCategory,
  parseKind,
  parseSearchText,
  parseSkillSlug,
  parseStatus,
  postFieldForCode,
} from './post-rules';

describe('post rules', () => {
  it('offers session lengths from 15 minutes to 3 hours in 15-minute steps', () => {
    expect(SESSION_MINUTE_OPTIONS[0]).toBe(15);
    expect(SESSION_MINUTE_OPTIONS.at(-1)).toBe(180);
    expect(SESSION_MINUTE_OPTIONS.length).toBe(12);
  });

  it('formats minutes for people', () => {
    expect(formatMinutes(45)).toBe('45 min');
    expect(formatMinutes(60)).toBe('1 h');
    expect(formatMinutes(90)).toBe('1 h 30 min');
  });

  it('drops URL values the API would refuse instead of sending them', () => {
    expect(parseKind('offer')).toBe('offer');
    expect(parseKind('both')).toBeUndefined();
    expect(parseCategory('home')).toBe('home');
    expect(parseCategory('Home')).toBeUndefined();
    expect(parseStatus('archived')).toBe('archived');
    expect(parseStatus('deleted')).toBeUndefined();
    expect(parseSkillSlug('bike-repair')).toBe('bike-repair');
    expect(parseSkillSlug('Bike Repair')).toBeUndefined();
    expect(parseSkillSlug('-bike')).toBeUndefined();
  });

  it('trims search text and caps it at 100 characters', () => {
    expect(parseSearchText('  react ')).toBe('react');
    expect(parseSearchText('   ')).toBeUndefined();
    expect(parseSearchText('x'.repeat(150))?.length).toBe(100);
  });

  it('maps API validation codes to editor fields', () => {
    expect(postFieldForCode('post.skill_unknown')).toBe('skill');
    expect(postFieldForCode('post.title_length')).toBe('title');
    expect(postFieldForCode('post.session_minutes_invalid')).toBe('sessionMinutes');
    expect(postFieldForCode('post.stale_version')).toBeNull();
  });
});
