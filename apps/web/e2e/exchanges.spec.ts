import type { Locator, Page } from '@playwright/test';
import { expect, test } from '@playwright/test';

import { join, setVisibility, uniqueTag } from './support/members';

/** Replaces the week with one window per day at the same local times. */
async function saveEveryDay(page: Page, zone: string, start: string, end: string): Promise<void> {
  await page.goto('/availability');
  await expect(page.getByRole('heading', { name: 'Weekly availability' })).toBeVisible();
  await page.getByLabel('Time zone').fill(zone);
  while ((await page.getByRole('button', { name: /^Remove/ }).count()) > 0) {
    await page.getByRole('button', { name: /^Remove/ }).first().click();
  }
  await page.getByRole('button', { name: 'Add a window' }).click();
  await page.locator('#window-day-0').selectOption('monday');
  await page.locator('#window-start-0').selectOption(start);
  await page.locator('#window-end-0').selectOption(end);
  for (let i = 1; i < 7; i++) {
    await page.getByRole('button', { name: 'Add a window' }).click();
  }
  await page.getByRole('button', { name: 'Save week' }).click();
  await expect(page.getByRole('status').filter({ hasText: `Saved 7 windows in ${zone}.` })).toBeVisible();
}

/** Minutes after midnight of the first `HH:mm` in a cell. */
async function clockMinutes(cell: Locator): Promise<number> {
  const match = /(\d{2}):(\d{2})/.exec(await cell.innerText());
  expect(match).not.toBeNull();
  return Number(match?.[1]) * 60 + Number(match?.[2]);
}

test.describe('exchange invitations', () => {
  test('invite, see both local times, refuse a duplicate, accept, recover from a stale tab and cancel', async ({ browser }) => {
    const tag = uniqueTag();
    const author = await join(browser, `E2E ${tag} Author`, `author-${tag}@example.org`);
    await setVisibility(author.page, 'Public');
    const requester = await join(browser, `E2E ${tag} Learner`, `learner-${tag}@example.org`);
    await setVisibility(requester.page, 'Public');

    // Madrid lunch breaks against Bogotá early mornings: in winter Madrid is 6 hours ahead.
    await saveEveryDay(author.page, 'Europe/Madrid', '13:00', '15:00');
    await saveEveryDay(requester.page, 'America/Bogota', '06:30', '08:30');

    // The author publishes a one-hour offer.
    const title = `Window light portraits ${tag}`;
    await author.page.goto('/board/new');
    await author.page.locator('#post-skill').selectOption({ index: 1 });
    await author.page.getByLabel('Title').fill(title);
    await author.page.getByLabel('Session length').selectOption({ label: '1 h' });
    await author.page.getByRole('button', { name: 'Publish' }).click();
    await author.page.waitForURL(/\/board\/mine/);

    // The learner invites from the board.
    const board = requester.page;
    await board.goto(`/board?q=${encodeURIComponent(tag)}`);
    const card = board.locator('cs-post-card').filter({ hasText: title });
    await card.getByRole('button', { name: /Ask for a session/ }).click();
    await card.getByLabel(/Message to/).fill('Could we start with window light?');
    await card.getByRole('button', { name: 'Send invitation' }).click();
    await expect(card.getByText(`Invitation sent to ${author.name}.`)).toBeVisible();
    await card.getByRole('link', { name: 'See the invitation and suggested times' }).click();
    await expect(board.getByRole('heading', { name: title })).toBeVisible();
    await expect(board.getByText('Waiting for an answer')).toBeVisible();

    // Each member sees their own clock first; the other column is 6 hours apart.
    await expect(board.getByRole('columnheader', { name: 'Your time (America/Bogota)' })).toBeVisible();
    await expect(board.getByRole('columnheader', { name: `${author.name}'s time (Europe/Madrid)` })).toBeVisible();
    const firstRow = board.locator('table.slots tbody tr').first();
    await expect(firstRow.locator('td').nth(0)).toContainText('(UTC-05:00)');
    await expect(firstRow.locator('td').nth(1)).toContainText('(UTC+01:00)');
    const own = await clockMinutes(firstRow.locator('td').nth(0));
    const theirs = await clockMinutes(firstRow.locator('td').nth(1));
    expect(theirs - own).toBe(360);
    expect(own).toBeGreaterThanOrEqual(7 * 60);
    expect(own).toBeLessThanOrEqual(7 * 60 + 30);

    // A second invitation for the same post is refused with a pointer to the first.
    const again = await browser.newPage({ storageState: await board.context().storageState() });
    await again.goto(`/board?q=${encodeURIComponent(tag)}`);
    const sameCard = again.locator('cs-post-card').filter({ hasText: title });
    await sameCard.getByRole('button', { name: /Ask for a session/ }).click();
    await sameCard.getByRole('button', { name: 'Send invitation' }).click();
    await expect(sameCard.getByRole('alert')).toContainText('You already have an open invitation for this post.');
    await expect(sameCard.getByRole('link', { name: 'Your sent exchanges' })).toBeVisible();
    await again.close();

    // The author accepts from their received list.
    await author.page.goto('/exchanges');
    await author.page.getByRole('link', { name: title }).click();
    await expect(author.page.getByRole('columnheader', { name: 'Your time (Europe/Madrid)' })).toBeVisible();
    await expect(author.page.getByText('Could we start with window light?')).toBeVisible();
    await author.page.getByRole('button', { name: 'Accept' }).click();
    await expect(author.page.getByRole('status').filter({ hasText: 'You accepted.' })).toBeVisible();

    // The learner's tab still shows the invitation as unanswered: withdrawing hits 409 and reloads.
    await board.getByRole('button', { name: 'Withdraw…' }).click();
    await board.getByRole('button', { name: 'Withdraw', exact: true }).click();
    await expect(board.getByRole('alert')).toContainText('changed in another tab or by the other member');
    await expect(board.getByText('Accepted', { exact: true })).toBeVisible();

    // Now either side may call it off; the reason is kept in the history.
    await board.getByRole('button', { name: 'Cancel exchange…' }).click();
    await board.getByLabel(/Reason/).fill('Moving house that week');
    await board.getByRole('button', { name: 'Cancel exchange', exact: true }).click();
    await expect(board.getByRole('status').filter({ hasText: 'The exchange is cancelled.' })).toBeVisible();
    await expect(board.locator('table.slots')).toHaveCount(0);

    await author.page.reload();
    const history = author.page.locator('ol.history li');
    await expect(history).toHaveCount(3);
    await expect(history.nth(0)).toContainText(`${requester.name} sent the invitation`);
    await expect(history.nth(1)).toContainText('You accepted');
    await expect(history.nth(2)).toContainText(`${requester.name} cancelled`);
    await expect(history.nth(2)).toContainText('Moving house that week');
    await expect(author.page.getByRole('group', { name: 'Next step' })).toHaveCount(0);
  });

  test('the availability editor flags overlaps without saving', async ({ browser }) => {
    const tag = uniqueTag();
    const member = await join(browser, `E2E ${tag} Week`, `week-${tag}@example.org`);
    const page = member.page;
    await page.goto('/availability');
    await page.getByRole('button', { name: 'Add a window' }).click();
    await page.getByRole('button', { name: 'Add a window' }).click();
    await page.locator('#window-day-1').selectOption('monday');
    await page.locator('#window-start-1').selectOption('19:00');
    await page.locator('#window-end-1').selectOption('21:00');
    await page.getByRole('button', { name: 'Save week' }).click();
    await expect(page.locator('#window-error-1')).toHaveText('Overlaps Monday 18:00–20:00.');
    await expect(page.locator('#window-end-1')).toBeFocused();

    await page.locator('#window-start-1').selectOption('20:00');
    await page.locator('#window-end-1').selectOption('24:00');
    await page.getByRole('button', { name: 'Save week' }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Saved 2 windows in America/Bogota.' })).toBeVisible();
    await page.reload();
    await expect(page.locator('#window-end-1')).toHaveValue('24:00');
  });
});
