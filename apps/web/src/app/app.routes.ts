import type { Routes } from '@angular/router';

import { requireSignedIn, requireVisitor } from './core/auth/auth.guards';
import { requireRole } from './core/navigation/role.guard';

const placeholder = () =>
  import('./features/placeholder/placeholder').then((m) => m.Placeholder);

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    title: 'CircleShift',
    loadComponent: () => import('./features/home/home').then((m) => m.Home),
  },
  {
    path: 'join',
    title: 'Join · CircleShift',
    canActivate: [requireVisitor],
    loadComponent: () => import('./features/auth/join').then((m) => m.Join),
  },
  {
    path: 'sign-in',
    title: 'Sign in · CircleShift',
    canActivate: [requireVisitor],
    loadComponent: () => import('./features/auth/sign-in').then((m) => m.SignIn),
  },
  {
    path: 'profile',
    title: 'Your profile · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/profile/profile-editor').then((m) => m.ProfileEditor),
  },
  {
    path: 'members',
    title: 'Members · CircleShift',
    loadComponent: () => import('./features/members/member-directory').then((m) => m.MemberDirectory),
  },
  {
    path: 'members/:id',
    title: 'Member · CircleShift',
    loadComponent: () => import('./features/members/member-profile').then((m) => m.MemberProfile),
  },
  {
    path: 'board',
    title: 'Offers & requests · CircleShift',
    loadComponent: () => import('./features/posts/post-board').then((m) => m.PostBoard),
  },
  {
    path: 'board/new',
    title: 'New post · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/posts/post-editor').then((m) => m.PostEditor),
  },
  {
    path: 'board/mine',
    title: 'Your posts · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/posts/my-posts').then((m) => m.MyPosts),
  },
  {
    path: 'board/:id/edit',
    title: 'Edit post · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/posts/post-editor').then((m) => m.PostEditor),
  },
  {
    path: 'matches',
    title: 'Matches · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/matching/match-list').then((m) => m.MatchList),
  },
  {
    path: 'exchanges',
    title: 'Exchanges · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/exchanges/exchange-list').then((m) => m.ExchangeList),
  },
  {
    path: 'exchanges/:id',
    title: 'Exchange · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/exchanges/exchange-detail').then((m) => m.ExchangeDetail),
  },
  {
    path: 'conversations',
    title: 'Messages · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/messaging/conversation-list').then((m) => m.ConversationList),
  },
  {
    path: 'conversations/:id',
    title: 'Conversation · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/messaging/conversation-thread').then((m) => m.ConversationThread),
  },
  {
    path: 'availability',
    title: 'Weekly availability · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/exchanges/availability-editor').then((m) => m.AvailabilityEditor),
  },
  {
    path: 'sessions/:id',
    title: 'Session · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/sessions/session-detail').then((m) => m.SessionDetail),
  },
  {
    path: 'wallet',
    title: 'Wallet · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/wallet/wallet-page').then((m) => m.WalletPage),
  },
  {
    path: 'circles',
    title: 'Circles · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/circles/circle-list').then((m) => m.CircleList),
  },
  {
    path: 'circles/events/:id',
    title: 'Circle event · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/circles/circle-event').then((m) => m.CircleEventPage),
  },
  {
    path: 'circles/:id',
    title: 'Circle · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/circles/circle-detail').then((m) => m.CircleDetail),
  },
  {
    path: 'activity',
    title: 'Community activity · CircleShift',
    canMatch: [requireRole('coordinator', 'admin')],
    loadComponent: () => import('./features/metrics/activity-dashboard').then((m) => m.ActivityDashboard),
  },
  {
    path: 'moderation',
    title: 'Moderation · CircleShift',
    canMatch: [requireRole('moderator', 'admin')],
    loadComponent: () => import('./features/moderation/moderation-queue').then((m) => m.ModerationQueue),
  },
  {
    path: 'moderation/cases/:id',
    title: 'Moderation case · CircleShift',
    canMatch: [requireRole('moderator', 'admin')],
    loadComponent: () => import('./features/moderation/moderation-case').then((m) => m.ModerationCase),
  },
  {
    path: 'decisions',
    title: 'Moderation decisions · CircleShift',
    canActivate: [requireSignedIn],
    loadComponent: () => import('./features/moderation/my-decisions').then((m) => m.MyDecisions),
  },
  {
    path: 'admin',
    title: 'Admin · CircleShift',
    canMatch: [requireRole('admin')],
    loadComponent: placeholder,
    data: {
      heading: 'Admin',
      summary: 'Community policy versions, the skill catalog and role assignments.',
    },
  },
  {
    path: '**',
    title: 'Not found · CircleShift',
    loadComponent: () => import('./shared/not-found/not-found').then((m) => m.NotFound),
  },
];
