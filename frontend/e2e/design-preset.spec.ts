import {expect, test} from '@playwright/test';

import {signedIn} from './support/screens';

// The design selection in Settings > Appearance (the library's own `PresetService` and Design
// control, which offers the built-in presets with no app configuration). Warm is the default:
// since @lifekit-hq 7.0.0 no `data-preset` on <html> means Warm, and Calm is `data-preset="calm"`.
// The choice is kept on the device under `cmn-preset`.
const html = 'html';

test.describe('design preset', () => {
  test.beforeEach(async ({page}) => {
    await signedIn(page);
  });

  test('Warm is the default and the Design control shows it chosen', async ({page}) => {
    await page.goto('/settings');
    await expect(page.locator(html)).not.toHaveAttribute('data-preset', /.*/);
    const design = page.getByRole('radiogroup', {name: 'Design'});
    await expect(design.getByRole('radio', {name: 'Warm'})).toBeChecked();
    await expect(design.getByRole('radio', {name: 'Calm'})).not.toBeChecked();
  });

  test('switching to Calm restyles the app at once, and back to Warm is kept across a reload', async ({
    page,
  }) => {
    await page.goto('/settings');
    const design = page.getByRole('radiogroup', {name: 'Design'});

    await design.getByRole('radio', {name: 'Calm'}).click();
    await expect(page.locator(html)).toHaveAttribute('data-preset', 'calm');
    await expect(design.getByRole('radio', {name: 'Calm'})).toBeChecked();

    await design.getByRole('radio', {name: 'Warm'}).click();
    await expect(page.locator(html)).not.toHaveAttribute('data-preset', /.*/);
    expect(await page.evaluate(() => localStorage.getItem('cmn-preset'))).toBe('warm');

    await page.reload();
    await expect(page.locator(html)).not.toHaveAttribute('data-preset', /.*/);
    await expect(
      page.getByRole('radiogroup', {name: 'Design'}).getByRole('radio', {name: 'Warm'})
    ).toBeChecked();
  });
});
