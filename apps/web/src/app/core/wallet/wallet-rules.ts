import { formatMinutes } from '../posts/post-rules';
import type { BookedSession, SessionParticipant, WalletEntry } from './wallet.api';

/** `+1 h`, `−45 min`, `0 min`: credits are minutes, signed from the wallet's point of view. */
export function formatCredits(minutes: number): string {
  if (minutes === 0) return '0 min';
  return `${minutes > 0 ? '+' : '−'}${formatMinutes(Math.abs(minutes))}`;
}

/** Where a booked session stands for the viewer, in the order a session goes through. */
export type SessionStage =
  | 'upcoming'
  | 'confirm_now'
  | 'waiting_for_other'
  | 'settled'
  | 'completed_unsettled'
  | 'cancelled';

export function sessionStage(session: BookedSession, now: Date): SessionStage {
  if (session.status === 'cancelled') return 'cancelled';
  if (session.status === 'completed') return session.settlement === 'settled' ? 'settled' : 'completed_unsettled';
  if (new Date(session.end).getTime() > now.getTime()) return 'upcoming';
  return session.confirmedByMe ? 'waiting_for_other' : 'confirm_now';
}

export const STAGE_LABELS: Readonly<Record<SessionStage, string>> = {
  upcoming: 'Booked',
  confirm_now: 'Waiting for your confirmation',
  waiting_for_other: 'Waiting for the other member',
  settled: 'Completed · credits settled',
  completed_unsettled: 'Completed · settling credits',
  cancelled: 'Cancelled',
};

export interface SessionSides {
  readonly me: SessionParticipant;
  readonly other: SessionParticipant;
  readonly iTeach: boolean;
}

/** The viewer's side and the other member's; `null` when the viewer is neither (the API would not return it). */
export function sides(session: BookedSession, memberId: string | undefined): SessionSides | null {
  if (memberId === session.provider.id) return { me: session.provider, other: session.learner, iTeach: true };
  if (memberId === session.learner.id) return { me: session.learner, other: session.provider, iTeach: false };
  return null;
}

/** What settling this session does (or did) to the viewer's wallet, in words. */
export function settlementText(session: BookedSession, memberId: string | undefined): string {
  const side = sides(session, memberId);
  if (!side) return '';
  const amount = formatMinutes(session.minutes);
  const verb = side.iTeach ? 'earn' : 'spend';
  if (session.status === 'cancelled') return 'Cancelled before it started, so no credits move.';
  if (session.settlement === 'settled') return side.iTeach ? `You earned ${amount} of credits.` : `You spent ${amount} of credits.`;
  if (session.status === 'completed') return `Both of you confirmed; ${amount} of credits are being settled.`;
  return `Once you both confirm it took place, you ${verb} ${amount} of credits. Until then nothing moves${
    side.iTeach ? '' : ', but the minutes are held in your wallet'
  }.`;
}

/** Who still has to confirm, from the viewer's side. */
export function confirmationText(session: BookedSession, memberId: string | undefined): string {
  const side = sides(session, memberId);
  if (!side || session.status !== 'scheduled') return '';
  const otherConfirmed = session.confirmations.some((confirmation) => confirmation.memberId === side.other.id);
  if (session.confirmedByMe && otherConfirmed) return 'You both confirmed.';
  if (session.confirmedByMe) return `You confirmed. Waiting for ${side.other.displayName}.`;
  if (otherConfirmed) return `${side.other.displayName} confirmed. Your confirmation settles the credits.`;
  return 'Neither of you has confirmed yet.';
}

/** A wallet entry in words. */
export function entryDescription(entry: WalletEntry): string {
  switch (entry.postingType) {
    case 'grant':
      return 'Starting credits from the community pool';
    case 'earn':
      return entry.counterpart ? `Taught ${entry.counterpart.displayName}` : 'Taught a session';
    case 'spend':
      return entry.counterpart ? `Learned from ${entry.counterpart.displayName}` : 'Learned in a session';
    case 'issue':
      return 'Issued from the community pool';
  }
}

/** Friendlier text for the session and wallet error codes a member can run into. */
export function sessionProblem(code: string, message: string): string {
  switch (code) {
    case 'credits.insufficient':
      return 'The learner does not have enough free credits for this session. Credits held by other booked sessions count as used.';
    case 'session.conflict':
      return 'One of you already has a session at this time. Pick another slot.';
    case 'session.outside_availability':
      return 'This time is no longer inside both weekly availabilities. The suggestions have been refreshed.';
    case 'session.stale_revision':
      return 'The other member confirmed at the same moment. The session has been reloaded; confirm again if you still need to.';
    case 'session.not_finished':
      return 'You can confirm once the session has ended.';
    case 'session.invalid_transition':
      return `${message} It has been reloaded.`;
    default:
      return message;
  }
}
