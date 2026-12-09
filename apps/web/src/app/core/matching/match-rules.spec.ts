import type { MatchReason } from './matches.api';
import { matchProblem, reasonText, scoreLabel, scorePercent } from './match-rules';

function reason(code: string, values: Partial<MatchReason> = {}): MatchReason {
  return { code, skills: [], keywords: [], languages: [], ...values };
}

describe('match rules', () => {
  it('words each reason from the reader’s side', () => {
    expect(reasonText(reason('same_skill', { skills: ['Gardening'] }), 'offer')).toBe('Offers Gardening');
    expect(reasonText(reason('same_skill', { skills: ['Gardening'] }), 'request')).toBe('Asks for Gardening');
    expect(reasonText(reason('related_skill', { skills: ['Photo editing'] }), 'offer')).toBe('Offers a related skill: Photo editing');
    expect(reasonText(reason('shared_keywords', { keywords: ['light', 'portrait', 'studio'] }), 'offer')).toBe(
      'Their post mentions “light”, “portrait” and “studio”',
    );
    expect(reasonText(reason('reciprocal_skill', { skills: ['React', 'Spreadsheets'] }), 'offer')).toBe(
      'Could learn React and Spreadsheets from you in return',
    );
    expect(reasonText(reason('reciprocal_skill', { skills: ['React'] }), 'request')).toBe('Could teach you in return: React');
    expect(reasonText(reason('availability_overlap'), 'offer')).toBe('Your weekly times overlap in the next two weeks');
    expect(reasonText(reason('shared_language', { languages: ['es', 'en'] }), 'offer')).toBe('You both speak Spanish and English');
  });

  it('falls back to a neutral sentence for codes it does not know', () => {
    expect(reasonText(reason('something_new'), 'offer')).toBe('Another matching factor');
  });

  it('shows scores as clamped whole percentages with words', () => {
    expect(scorePercent(0.8836)).toBe(88);
    expect(scorePercent(1.4)).toBe(100);
    expect(scorePercent(-1)).toBe(0);
    expect(scorePercent(Number.NaN)).toBe(0);
    expect(scoreLabel(0.7)).toBe('Strong match');
    expect(scoreLabel(0.33)).toBe('Possible match');
    expect(scoreLabel(0.45)).toBe('Good match');
  });

  it('explains the matching errors', () => {
    expect(matchProblem('matches.post_not_published', 'x')).toContain('Publish this post');
    expect(matchProblem('matches.post_not_found', 'x')).toContain('not one of yours');
    expect(matchProblem('other', 'Server says no')).toBe('Server says no');
  });
});
