import { BOOKED } from './fixtures';
import type { BookedSession, WalletEntry } from './wallet.api';
import {
  confirmationText,
  entryDescription,
  formatCredits,
  sessionProblem,
  sessionStage,
  settlementText,
  sides,
} from './wallet-rules';

const before = new Date('2026-03-21T14:30:00Z');
const after = new Date('2026-03-21T15:00:00Z');

describe('wallet rules', () => {
  it('formats signed credit minutes', () => {
    expect(formatCredits(60)).toBe('+1 h');
    expect(formatCredits(-45)).toBe('−45 min');
    expect(formatCredits(-90)).toBe('−1 h 30 min');
    expect(formatCredits(0)).toBe('0 min');
  });

  it('walks a session from booked to confirmations to settled', () => {
    expect(sessionStage(BOOKED, before)).toBe('upcoming');
    // The end itself counts as ended, like the API.
    expect(sessionStage(BOOKED, after)).toBe('confirm_now');
    expect(sessionStage({ ...BOOKED, confirmedByMe: true }, after)).toBe('waiting_for_other');
    const completed: BookedSession = { ...BOOKED, status: 'completed', settlement: 'settled', settlementJournal: { journalId: 'j1', postedAt: '2026-03-21T16:00:00Z' } };
    expect(sessionStage(completed, after)).toBe('settled');
    expect(sessionStage({ ...completed, settlement: 'awaiting_confirmations', settlementJournal: null }, after)).toBe('completed_unsettled');
    expect(sessionStage({ ...BOOKED, status: 'cancelled', settlement: 'not_settled' }, after)).toBe('cancelled');
  });

  it('describes the session from each side', () => {
    expect(sides(BOOKED, 'laura')?.other.displayName).toBe('Tomás R.');
    expect(sides(BOOKED, 'tomas')?.iTeach).toBeTrue();
    expect(sides(BOOKED, 'someone-else')).toBeNull();

    expect(settlementText(BOOKED, 'laura')).toBe(
      'Once you both confirm it took place, you spend 1 h of credits. Until then nothing moves, but the minutes are held in your wallet.',
    );
    expect(settlementText(BOOKED, 'tomas')).toBe('Once you both confirm it took place, you earn 1 h of credits. Until then nothing moves.');
    const settled: BookedSession = { ...BOOKED, status: 'completed', settlement: 'settled' };
    expect(settlementText(settled, 'laura')).toBe('You spent 1 h of credits.');
    expect(settlementText(settled, 'tomas')).toBe('You earned 1 h of credits.');
    expect(settlementText({ ...BOOKED, status: 'cancelled', settlement: 'not_settled' }, 'laura')).toContain('no credits move');
  });

  it('says who still has to confirm', () => {
    expect(confirmationText(BOOKED, 'laura')).toBe('Neither of you has confirmed yet.');
    const tomasConfirmed: BookedSession = { ...BOOKED, confirmations: [{ memberId: 'tomas', confirmedAt: '2026-03-21T15:05:00Z' }] };
    expect(confirmationText(tomasConfirmed, 'laura')).toBe('Tomás R. confirmed. Your confirmation settles the credits.');
    expect(confirmationText({ ...tomasConfirmed, confirmedByMe: true }, 'tomas')).toBe('You confirmed. Waiting for Laura M..');
  });

  it('describes ledger entries without inventing a counterpart', () => {
    const entry: WalletEntry = {
      id: 'e1',
      journalId: 'j1',
      kind: 'session_settlement',
      postingType: 'spend',
      deltaMinutes: -60,
      balanceAfter: 60,
      memo: 'Session of 60 minutes',
      postedAt: '2026-03-21T16:00:00Z',
      sessionId: 's1',
      exchangeId: 'x1',
      counterpart: { id: 'tomas', displayName: 'Tomás R.' },
    };
    expect(entryDescription(entry)).toBe('Learned from Tomás R.');
    expect(entryDescription({ ...entry, postingType: 'earn', counterpart: null })).toBe('Taught a session');
    expect(entryDescription({ ...entry, kind: 'bootstrap_grant', postingType: 'grant', sessionId: null, counterpart: null })).toBe(
      'Starting credits from the community pool',
    );
  });

  it('never repeats a balance in the refusal shown to whoever booked', () => {
    expect(sessionProblem('credits.insufficient', 'raw')).not.toMatch(/\d/);
    expect(sessionProblem('session.stale_revision', 'raw')).toContain('reloaded');
    expect(sessionProblem('other.code', 'Raw message')).toBe('Raw message');
  });
});
