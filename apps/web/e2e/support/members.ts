import type { Browser, Page } from '@playwright/test';
import { expect } from '@playwright/test';

export const PASSWORD = 'correct horse battery';

/** A suffix that keeps names and emails unique across runs against the same database. */
export function uniqueTag(): string {
  return `${Date.now().toString(36)}${Math.floor(Math.random() * 1296).toString(36)}`;
}

export interface Joined {
  readonly page: Page;
  readonly name: string;
  readonly email: string;
}

/** Fills step 1 of onboarding (the account) on an open /join page. */
export async function fillAccountStep(page: Page, name: string, email: string): Promise<void> {
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(PASSWORD);
  await page.getByLabel('Display name').fill(name);
  await page.getByLabel('Time zone').fill('America/Bogota');
}

/** Joins in a fresh browser context and lands on step 2 (profile, hidden). */
export async function join(browser: Browser, name: string, email: string): Promise<Joined> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await page.goto('/join');
  await fillAccountStep(page, name, email);
  await page.getByLabel(/18 or older/).check();
  await page.getByRole('button', { name: 'Create account' }).click();
  await page.waitForURL(/\/profile\?welcome=1$/);
  await expect(page.getByRole('heading', { name: 'Set up your profile' })).toBeVisible();
  return { page, name, email };
}

/** Saves a visibility choice from the profile editor. */
export async function setVisibility(page: Page, label: 'Hidden' | 'Members' | 'Public'): Promise<void> {
  await page.getByRole('radio', { name: label }).check();
  await page.getByRole('button', { name: 'Save profile' }).click();
  await expect(page.getByRole('status').filter({ hasText: `Visibility: ${label}` })).toBeVisible();
}

/** The signed-in member's id, read from the session endpoint with the page's cookies. */
export async function memberIdOf(page: Page): Promise<string> {
  const response = await page.request.get('/api/v1/auth/me');
  expect(response.ok()).toBe(true);
  const me = (await response.json()) as { id: string };
  return me.id;
}
