import type { Page } from '@playwright/test';
import { expect, test } from '@playwright/test';

import { join, memberIdOf, setVisibility, uniqueTag } from './support/members';

/** What a profile URL shows when the API answers 404, whatever the reason. */
async function expectUnavailable(page: Page, memberId: string): Promise<void> {
  await page.goto(`/members/${memberId}`);
  await expect(page.getByRole('heading', { name: 'Profile not available' })).toBeVisible();
  await expect(page.getByText('This profile does not exist or is not visible to you.')).toBeVisible();
}

async function directoryNames(page: Page, query: string): Promise<string[]> {
  await page.goto(`/members?q=${encodeURIComponent(query)}`);
  await expect(page.getByRole('status').filter({ hasText: /found/ })).toBeVisible();
  return page.locator('ul.members li a').allTextContents();
}

test.describe('profile visibility', () => {
  test('hidden profiles stay out of the directory and look like missing ones', async ({ browser }) => {
    const tag = uniqueTag();
    const hidden = await join(browser, `E2E ${tag} Hidden`, `hidden-${tag}@example.org`);
    const members = await join(browser, `E2E ${tag} Members`, `members-${tag}@example.org`);
    await setVisibility(members.page, 'Members');
    const open = await join(browser, `E2E ${tag} Public`, `public-${tag}@example.org`);
    await setVisibility(open.page, 'Public');
    const viewer = await join(browser, `E2E ${tag} Viewer`, `viewer-${tag}@example.org`);
    const visitor = await browser.newPage();

    const hiddenId = await memberIdOf(hidden.page);
    const membersId = await memberIdOf(members.page);

    // Signed-in member: members-only and public profiles, never hidden ones.
    expect(await directoryNames(viewer.page, `E2E ${tag}`)).toEqual([members.name, open.name].sort());
    await expectUnavailable(viewer.page, hiddenId);

    // Visitor: public profiles only.
    expect(await directoryNames(visitor, `E2E ${tag}`)).toEqual([open.name]);
    await expectUnavailable(visitor, membersId);
    await expectUnavailable(visitor, hiddenId);

    // A made-up id gets exactly the same page.
    await expectUnavailable(viewer.page, '00000000-0000-7000-8000-000000000000');

    // The owner still sees their own hidden profile.
    await hidden.page.goto(`/members/${hiddenId}`);
    await expect(hidden.page.getByRole('heading', { name: hidden.name })).toBeVisible();
    await expect(hidden.page.getByRole('link', { name: 'Edit your profile' })).toBeVisible();
  });

  test('blocking with the keyboard hides both members from each other until unblocked', async ({ browser }) => {
    const tag = uniqueTag();
    const ana = await join(browser, `E2E ${tag} Ana`, `ana-${tag}@example.org`);
    await setVisibility(ana.page, 'Members');
    const bruno = await join(browser, `E2E ${tag} Bruno`, `bruno-${tag}@example.org`);
    await setVisibility(bruno.page, 'Members');
    const anaId = await memberIdOf(ana.page);
    const brunoId = await memberIdOf(bruno.page);

    // Open Ana's profile from the directory with the keyboard.
    const page = bruno.page;
    expect(await directoryNames(page, `E2E ${tag}`)).toEqual([ana.name]);
    await page.getByRole('link', { name: ana.name, exact: true }).press('Enter');
    await page.waitForURL(new RegExp(`/members/${anaId}$`));
    await expect(page.getByRole('heading', { name: ana.name })).toBeFocused();

    // Opening the confirmation puts focus on Cancel; Escape goes back.
    const start = page.getByRole('button', { name: `Block ${ana.name}` });
    const cancel = page.getByRole('button', { name: 'Cancel' });
    const confirm = page.getByRole('button', { name: `Yes, block ${ana.name}` });
    await start.press('Enter');
    await expect(cancel).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(start).toBeFocused();
    await expect(confirm).toHaveCount(0);

    // Enter on Cancel closes it too; nothing is blocked either way.
    await start.press('Enter');
    await expect(cancel).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(start).toBeFocused();

    await start.press('Enter');
    await expect(cancel).toBeFocused();
    await page.keyboard.press('Shift+Tab');
    await expect(confirm).toBeFocused();
    await page.keyboard.press('Enter');

    // Lands on the block list, focused there.
    await page.waitForURL(/\/profile#blocked-title$/);
    await expect(page.getByRole('heading', { name: 'Blocked members' })).toBeFocused();
    const unblock = page.getByRole('button', { name: `Unblock ${ana.name}` });
    await expect(unblock).toBeVisible();

    // Neither sees the other, in the directory or by URL.
    expect(await directoryNames(page, `E2E ${tag}`)).toEqual([]);
    await expectUnavailable(page, anaId);
    expect(await directoryNames(ana.page, `E2E ${tag}`)).toEqual([]);
    await expectUnavailable(ana.page, brunoId);

    // Unblocking with the keyboard keeps focus in the section and says what happened.
    await page.goto('/profile');
    await unblock.press('Enter');
    await expect(page.getByText('You have not blocked anyone.')).toBeVisible();
    await expect(page.getByRole('status').filter({ hasText: `${ana.name} is unblocked.` })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Blocked members' })).toBeFocused();

    expect(await directoryNames(ana.page, `E2E ${tag}`)).toEqual([bruno.name]);
  });
});
