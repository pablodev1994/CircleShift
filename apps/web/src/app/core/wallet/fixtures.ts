import type { BookedSession } from './wallet.api';

/** Laura (Bogotá) learns from Tomás (Madrid) for an hour, on a Saturday before the European clock change (in the past, so it has ended). */
export const BOOKED: BookedSession = {
  id: 's1',
  exchangeId: 'x1',
  status: 'scheduled',
  revision: 1,
  provider: {
    id: 'tomas',
    displayName: 'Tomás R.',
    timeZoneId: 'Europe/Madrid',
    localStart: '2026-03-21T15:00:00+01:00',
    localEnd: '2026-03-21T16:00:00+01:00',
  },
  learner: {
    id: 'laura',
    displayName: 'Laura M.',
    timeZoneId: 'America/Bogota',
    localStart: '2026-03-21T09:00:00-05:00',
    localEnd: '2026-03-21T10:00:00-05:00',
  },
  start: '2026-03-21T14:00:00+00:00',
  end: '2026-03-21T15:00:00+00:00',
  minutes: 60,
  scheduledById: 'laura',
  confirmations: [],
  confirmedByMe: false,
  createdAt: '2026-03-14T10:00:00+00:00',
  completedAt: null,
  cancelledAt: null,
  settlement: 'awaiting_confirmations',
  settlementJournal: null,
};
