import {expect, test} from '@playwright/test';

import {signedIn} from './support/screens';

// The owner's ask on a phone: in the shop, a line that is not on the shelf is marked unavailable instead of deleted. It stays on
// the list, set aside with the shop it was not at; Done shopping files it into History and puts it back with what is to buy.
// The list, the close and the trips are a small stateful stand-in for the API.

test.use({viewport: {width: 390, height: 844}, hasTouch: true, isMobile: true});

interface Line {
  id: string;
  text: string;
  checked: boolean;
  store: string | null;
  boughtStore: string | null;
  unavailable: boolean;
  unavailableStore: string | null;
}

function line(id: string, text: string, over: Partial<Line> = {}): Record<string, unknown> {
  return {
    id,
    text,
    checked: false,
    addedAt: '2026-11-06T09:00:00Z',
    addedBy: {id: 'u1', name: 'Anna'},
    checkedAt: null,
    checkedBy: null,
    productId: null,
    store: null,
    imageUrl: null,
    boughtStore: null,
    quantity: null,
    note: null,
    unavailable: false,
    unavailableStore: null,
    ...over,
  };
}

test('a line marked unavailable stays on the list, and Done shopping files it into History', async ({
  page,
}) => {
  await signedIn(page);
  let items = [
    line('bread', 'Bread'),
    line('eggs', 'Eggs'),
    line('rice', 'Rice', {checked: true, boughtStore: 'lidl'}),
  ];
  let trips: unknown[] = [];
  const marked: unknown[] = [];
  await page.route('**/api/list', route => route.fulfill({json: {items}}));
  await page.route('**/api/list/items/*/unavailable', async route => {
    const id = new URL(route.request().url()).pathname.split('/')[4];
    const body = route.request().postDataJSON() as {store: string | null};
    marked.push({id, ...body});
    // The server takes the pick, else the plan's shop; here the plan names Lidl.
    items = items.map(i =>
      i['id'] === id ? {...i, unavailable: true, unavailableStore: body.store ?? 'lidl'} : i
    );
    await route.fulfill({json: items.find(i => i['id'] === id)});
  });
  await page.route('**/api/list/close', async route => {
    const ticked = items.filter(i => i['checked']);
    const missed = items.filter(i => i['unavailable']);
    trips = [
      {
        id: 'trip-1',
        closedAt: '2026-11-06T11:00:00Z',
        source: null,
        total: null,
        items: ticked.map(i => ({
          id: `t-${String(i['id'])}`,
          text: i['text'],
          checkedAt: '2026-11-06T10:30:00Z',
          checkedBy: {id: 'u1', name: 'Anna'},
          productId: null,
          price: null,
          store: null,
        })),
        unavailable: missed.map(i => ({
          id: `u-${String(i['id'])}`,
          text: i['text'],
          markedAt: '2026-11-06T10:20:00Z',
          markedBy: {id: 'u1', name: 'Anna'},
          store: i['unavailableStore'],
        })),
      },
    ];
    items = items
      .filter(i => !i['checked'])
      .map(i => ({...i, unavailable: false, unavailableStore: null}));
    await route.fulfill({status: 201, json: trips[0]});
  });
  await page.route('**/api/trips', route => route.fulfill({json: {trips, hasMore: false}}));

  await page.goto('/list');
  await expect(page.getByText('To buy · 2')).toBeVisible();

  await page.getByRole('button', {name: 'More for Bread'}).click();
  await page
    .locator('bk-item-actions-sheet')
    .getByRole('button', {name: 'Mark unavailable'})
    .click();

  await expect(page.locator('bk-item-actions-sheet')).toHaveCount(0);
  expect(marked).toEqual([{id: 'bread', store: null}]);
  const aside = page.getByTestId('unavailable');
  await expect(aside).toContainText('Unavailable · 1');
  await expect(aside.locator('cmn-list-item-row').filter({hasText: 'Bread'})).toContainText('Lidl');
  await expect(page.getByText('To buy · 1')).toBeVisible();

  await page.getByRole('button', {name: 'Done shopping'}).click();
  await expect(
    page.getByText(
      '1 ticked item and 1 marked unavailable go to History. The 2 not ticked stay on the list.'
    )
  ).toBeVisible();
  await page.getByRole('dialog').getByRole('button', {name: 'Done shopping'}).click();

  await expect(page.getByTestId('unavailable')).toHaveCount(0);
  await expect(page.getByText('To buy · 2')).toBeVisible();
  await expect(page.locator('cmn-list-item-row').filter({hasText: 'Bread'})).toHaveCount(1);

  await page.goto('/history');
  await expect(page.getByText('1 item · 1 unavailable')).toBeVisible();
  await page.locator('cmn-list-item-row').filter({hasText: '1 item · 1 unavailable'}).click();
  await expect(page.locator('cmn-list-item-row').filter({hasText: 'Bread'})).toContainText(
    'Unavailable at Lidl'
  );
});
