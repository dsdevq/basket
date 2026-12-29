import {settleScreen} from '@lifekit-hq/tokens/screen';
import {expect, type Route, test} from '@playwright/test';

import {signedIn} from './support/screens';

// The phone UX audit's `basket-boot` probe: a cold start with the session call held for 900 ms. The
// shell draws at once, so the page that arrives moves nothing (Apple HIG, Loading and Launching).
const SESSION_DELAY_MS = 900;
const MAX_SHIFT = 0.1;
// The page's data calls are held until it draws its skeleton, so the data always lands on a drawn
// skeleton, as on a slow phone. Answered at once, the data beats cmn-async-state's 200 ms show delay
// on an idle host and loses to it on a loaded one, so a page that moves only when its data lands on
// the skeleton would pass or fail by the host's load.
const PAGES = [
  '/list',
  '/history',
  '/shelf',
  '/plan',
  '/plan/by-shop',
  '/prices',
  '/promotions',
  '/scorecard',
  '/cards',
  '/cards/tesco',
  '/more',
  '/people',
  '/settings',
];
/** Pages that read no data of their own, so they draw no skeleton to wait for. */
const NO_DATA = new Set(['/more']);

for (const [name, viewport] of [
  ['phone', {width: 390, height: 844}],
  ['desktop', {width: 1280, height: 800}],
] as const) {
  test.describe(name, () => {
    test.use({viewport});

    for (const path of PAGES) {
      test(`${path}: a slow session and slow data shift the layout by less than ${MAX_SHIFT}`, async ({
        page,
      }) => {
        await signedIn(page);
        const held: Route[] = [];
        let answering = false;
        await page.route('**/api/**', route => {
          if (answering) {
            return route.fallback();
          }
          held.push(route);
          return undefined;
        });
        // Read before the app starts, not part of the data this test slows down.
        await page.route('**/api/errors/reporter', route => route.fulfill({json: {dsn: null}}));
        await page.route('**/api/session', async route => {
          await new Promise(resolve => setTimeout(resolve, SESSION_DELAY_MS));
          await route.fulfill({
            json: {authenticated: true, user: {id: 'u1', displayName: 'Denys', role: 'owner'}},
          });
        });
        await page.addInitScript(() => {
          const w = window as unknown as {__shift: () => number};
          let shift = 0;
          const add = (entries: PerformanceEntryList): void => {
            for (const entry of entries as unknown as {value: number; hadRecentInput: boolean}[]) {
              if (!entry.hadRecentInput) {
                shift += entry.value;
              }
            }
          };
          const observer = new PerformanceObserver(list => add(list.getEntries()));
          observer.observe({type: 'layout-shift', buffered: true});
          // Entries of the last frames may still wait for the observer's callback.
          w.__shift = () => {
            add(observer.takeRecords());
            return shift;
          };
        });

        await page.goto(path);
        // The shell is up before the session answers, holding the page's place.
        await expect(page.getByRole('status', {name: 'Loading'})).toBeVisible();
        await expect(page.locator('main')).toBeVisible();
        await expect(page.getByRole('status', {name: 'Loading'})).toHaveCount(0);
        if (!NO_DATA.has(path)) {
          await expect(page.locator('main cmn-skeleton').first()).toBeVisible();
        }
        answering = true;
        await Promise.all(held.splice(0).map(route => route.fallback()));
        await settleScreen(page);

        const shift = await page.evaluate(() =>
          (window as unknown as {__shift: () => number}).__shift()
        );
        expect(shift).toBeLessThan(MAX_SHIFT);
      });
    }
  });
}
