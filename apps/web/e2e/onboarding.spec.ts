import { expect, test } from '@playwright/test';

import { PASSWORD, fillAccountStep, join, uniqueTag } from './support/members';

test.describe('member onboarding', () => {
  test('adult confirmation is required before anything is sent', async ({ page }) => {
    const tag = uniqueTag();
    let registerCalls = 0;
    page.on('request', (request) => {
      if (request.url().endsWith('/api/v1/auth/register')) {
        registerCalls += 1;
      }
    });

    await page.goto('/join');
    await fillAccountStep(page, `E2E ${tag} Minor`, `minor-${tag}@example.org`);
    await page.getByRole('button', { name: 'Create account' }).click();

    await expect(page.getByText('Adult confirmation is required.')).toBeVisible();
    await expect(page.getByLabel(/18 or older/)).toBeFocused();
    expect(registerCalls).toBe(0);
  });

  test('visitors are sent to sign in and come back to their profile', async ({ browser, page }) => {
    const tag = uniqueTag();
    const member = await join(browser, `E2E ${tag} Returning`, `returning-${tag}@example.org`);
    await member.page.getByRole('button', { name: 'Sign out' }).click();
    await expect(member.page.getByRole('link', { name: 'Sign in' })).toBeVisible();

    await page.goto('/profile');
    await page.waitForURL(/\/sign-in\?returnUrl=%2Fprofile$/);
    await page.getByLabel('Email').fill(member.email.toUpperCase());
    await page.getByLabel('Password').fill(PASSWORD);
    await page.getByRole('button', { name: 'Sign in' }).click();
    await page.waitForURL(/\/profile$/);
    await expect(page.getByRole('heading', { name: 'Your profile' })).toBeFocused();
  });

  test('joins, starts hidden and sets up the profile with the keyboard only', async ({ browser }) => {
    const tag = uniqueTag();
    const { page, name } = await join(browser, `E2E ${tag} Ana`, `ana-${tag}@example.org`);

    // Step 2 starts at its heading, hidden by default.
    await expect(page.getByRole('heading', { name: 'Set up your profile' })).toBeFocused();
    await expect(page.getByRole('radio', { name: 'Hidden' })).toBeChecked();
    await expect(page.getByRole('link', { name: `Your profile: ${name}` })).toBeVisible();

    // An invalid tag is flagged on the field and nothing is saved.
    const languages = page.getByLabel('Languages you can exchange in');
    await languages.fill('ES, english');
    await languages.press('Enter');
    await expect(page.getByText('not: english')).toBeVisible();
    await expect(languages).toBeFocused();

    await languages.fill('ES, pt-br');
    await page.getByLabel('About you').fill('Bakes bread.\nLearning guitar.');

    // Arrow keys move inside the radio group; Enter submits the form.
    await page.getByRole('radio', { name: 'Hidden' }).focus();
    await page.keyboard.press('ArrowDown');
    await expect(page.getByRole('radio', { name: 'Members' })).toBeChecked();
    await page.keyboard.press('Enter');

    await expect(page.getByRole('status').filter({ hasText: 'Visibility: Members' })).toBeVisible();
    await expect(languages).toHaveValue('es, pt-BR');

    // Reload: the saved values come back from the API.
    await page.reload();
    await expect(page.getByRole('radio', { name: 'Members' })).toBeChecked();
    await expect(page.getByLabel('About you')).toHaveValue('Bakes bread.\nLearning guitar.');
  });

  test('the skip link stays on the page and moves focus to the content', async ({ page }) => {
    await page.goto('/members?q=nobody');
    await expect(page.getByRole('heading', { name: 'Members' })).toBeVisible();

    await page.keyboard.press('Tab');
    const skip = page.getByRole('link', { name: 'Skip to content' });
    await expect(skip).toBeFocused();
    await page.keyboard.press('Enter');

    await expect(page).toHaveURL(/\/members\?q=nobody$/);
    await expect(page.locator('main')).toBeFocused();
  });

  test('moving between pages puts focus on the new heading', async ({ page }) => {
    await page.goto('/');
    await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Members' }).press('Enter');
    await page.waitForURL(/\/members$/);
    await expect(page.getByRole('heading', { name: 'Members' })).toBeFocused();
  });
});
