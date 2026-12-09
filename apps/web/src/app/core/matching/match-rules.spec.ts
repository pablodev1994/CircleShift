import type { MatchReason } from './matches.api';
import {
  FEEDBACK_REASON_LABELS,
  feedbackProblem,
  isAiAssisted,
  matchProblem,
  reasonText,
  scoreLabel,
  scorePercent,
  scoreRows,
  similarityText,
} from './match-rules';
import { MATCH_FEEDBACK_REASONS } from './matches.api';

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

  it('breaks a score into weighted factors that add up to it', () => {
    const weights = { compatibility: 0.55, reciprocal: 0.25, availability: 0.2 };
    const rows = scoreRows({ compatibility: 0.88, reciprocal: 1, availability: 0.5 }, weights);
    expect(rows.map((row) => row.key)).toEqual(['compatibility', 'reciprocal', 'availability']);
    expect(rows.map((row) => row.adds)).toEqual([0.484, 0.25, 0.1]);
    expect(rows.reduce((sum, row) => sum + row.adds, 0)).toBeCloseTo(0.834, 4);
    expect(scoreRows({ compatibility: Number.NaN, reciprocal: 2, availability: -1 }, weights).map((row) => row.value)).toEqual([0, 1, 0]);
  });

  it('labels AI-assisted suggestions and names the model', () => {
    expect(isAiAssisted({ similaritySource: 'embedding' })).toBeTrue();
    expect(isAiAssisted({ similaritySource: 'keyword' })).toBeFalse();
    expect(isAiAssisted({ similaritySource: 'something-new' })).toBeFalse();
    expect(similarityText({ similaritySource: 'embedding' }, 'http:nomic@768')).toContain('http:nomic@768');
    expect(similarityText({ similaritySource: 'keyword' }, 'http:nomic@768')).toContain('No AI used');
  });

  it('has a label for every feedback reason and explains feedback errors', () => {
    expect(Object.keys(FEEDBACK_REASON_LABELS).sort()).toEqual([...MATCH_FEEDBACK_REASONS].sort());
    expect(feedbackProblem('matches.candidate_not_found', 'x')).toContain('no longer available');
    expect(feedbackProblem('matches.post_not_published', 'x')).toContain('Publish this post');
    expect(feedbackProblem('other', 'Raw message')).toBe('Raw message');
  });
});
