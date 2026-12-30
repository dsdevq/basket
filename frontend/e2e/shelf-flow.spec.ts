import {expect, test} from '@playwright/test';

import {PRODUCTS, signedIn} from './support/screens';

// The owner's flow on a phone (BASK-91, Browse): open Browse from the List, tap the products, find them on the List. The list is a small stateful stand-in for the API, so what the page posts is what comes back.

test.use({viewport: {width: 390, height: 844}, hasTouch: true, isMobile: true});

interface Posted {
  readonly productId?: string;
  readonly store?: string | null;
}

test('tap three products in Browse and they are on the list with no shop chosen', async ({
  page,
}) => {
  await signedIn(page);
  const items: Record<string, unknown>[] = [];
  const posted: Posted[] = [];
  await page.route('**/api/list', route => route.fulfill({json: {items}}));
  await page.route('**/api/list/items', async route => {
    const body = route.request().postDataJSON() as Posted;
    posted.push(body);
    const product = PRODUCTS.products.find(candidate => candidate.id === body.productId);
    const open = items.find(i => i['productId'] === body.productId && i['store'] === body.store);
    const item = open ?? {
      id: `new-${items.length}`,
      text: product?.name,
      checked: false,
      addedAt: '2026-11-06T10:00:00Z',
      addedBy: {id: 'u1', name: 'Anna'},
      checkedAt: null,
      checkedBy: null,
      productId: body.productId,
      store: body.store,
    };
    if (!open) {
      items.push(item);
    }
    await route.fulfill({status: open ? 200 : 201, json: item});
  });

  await page.goto('/list');
  await page.getByRole('button', {name: 'Browse products'}).click();

  const cards = page.locator('bk-browse-sheet [data-testid="aisle"] bk-shelf-card');
  await expect(cards).toHaveCount(4);
  const named = (name: string) => cards.filter({hasText: name});
  await expect(named('Whole milk 2L')).toContainText('Lidl €0.99');
  await expect(named('Whole milk 2L')).toContainText('Aldi €2.15');
  await expect(named('Whole milk 2L')).toContainText('Cheaper');

  for (const name of ['Whole milk 2L', 'Brennans sliced pan', 'Kerrygold butter']) {
    await named(name).locator('cmn-selectable-card button').click();
    await expect(named(name)).toContainText('On the list');
  }
  await named('Whole milk 2L').locator('cmn-selectable-card button').click({force: true});
  expect(posted).toEqual([
    {productId: 'p1', store: null},
    {productId: 'p2', store: null},
    {productId: 'p3', store: null},
  ]);

  await page.keyboard.press('Escape');
  const rows = page.locator('bk-list-line');
  await expect(rows).toHaveCount(3);
  await expect(rows.filter({hasText: 'Whole milk 2L'})).toHaveCount(1);
});

// The partner forms the list and compares: the info button on a tile opens the product at both shops, a tap on a shop
// puts the line there (its chip), and "Leave it to the plan" puts it on with no shop. Prices are dated 5 Nov in the mock, so
// the clock sits on 6 Nov: one day old, fresh.

test('the compare sheet shows the two shops with price, day and flags, and a tap on a shop sets its chip', async ({
  page,
}) => {
  await page.clock.setFixedTime(new Date('2026-11-06T10:00:00Z'));
  await signedIn(page);
  const items: Record<string, unknown>[] = [];
  const posted: Posted[] = [];
  const deleted: string[] = [];
  await page.route('**/api/list', route => route.fulfill({json: {items}}));
  await page.route('**/api/list/items/*', async route => {
    const id = route.request().url().split('/').pop() ?? '';
    deleted.push(id);
    items.splice(
      items.findIndex(item => item['id'] === id),
      1
    );
    await route.fulfill({status: 204});
  });
  await page.route('**/api/list/items', async route => {
    const body = route.request().postDataJSON() as Posted;
    posted.push(body);
    const item = {
      id: `new-${posted.length}`,
      text: 'Whole milk 2L',
      checked: false,
      addedAt: '2026-11-06T10:00:00Z',
      addedBy: {id: 'u1', name: 'Anna'},
      checkedAt: null,
      checkedBy: null,
      productId: body.productId,
      store: body.store,
    };
    items.push(item);
    await route.fulfill({status: 201, json: item});
  });

  await page.goto('/shelf');
  await expect(page).toHaveURL(/\/list$/);
  const milk = page
    .locator('bk-browse-sheet [data-testid="aisle"] bk-shelf-card')
    .filter({hasText: 'Whole milk 2L'});
  await milk.getByRole('button', {name: 'Details of Whole milk 2L'}).click();

  const sheet = page.locator('bk-compare-sheet');
  await expect(sheet).toBeVisible();
  const rows = sheet.locator('cmn-list-section').first().locator('cmn-list-item-row');
  await expect(rows).toHaveCount(3);
  await expect(rows.nth(0)).toContainText('Leave it to the plan');
  await expect(rows.nth(1)).toContainText('Lidl');
  await expect(rows.nth(1)).toContainText('€0.99');
  await expect(rows.nth(1)).toContainText('Seen 5 Nov');
  await expect(rows.nth(1)).not.toContainText('Old price');
  await expect(rows.nth(2)).toContainText('Aldi');
  await expect(rows.nth(2)).toContainText('€2.15');

  await rows.nth(2).locator('button').click();
  await expect(sheet).toHaveCount(0);
  expect(posted).toEqual([{productId: 'p1', store: 'aldi'}]);
  await expect(milk).toContainText('On the list');

  // Changing its mind moves the line: Lidl is added and the Aldi line goes.
  await milk.getByRole('button', {name: 'Details of Whole milk 2L'}).click();
  await expect(
    page.locator('bk-compare-sheet cmn-list-section').first().locator('cmn-list-item-row').nth(2)
  ).toContainText('On the list');
  await page
    .locator('bk-compare-sheet cmn-list-section')
    .first()
    .locator('cmn-list-item-row')
    .nth(1)
    .locator('button')
    .click();
  await expect(page.locator('bk-compare-sheet')).toHaveCount(0);
  expect(posted).toEqual([
    {productId: 'p1', store: 'aldi'},
    {productId: 'p1', store: 'lidl'},
  ]);
  expect(deleted).toEqual(['new-1']);
});

test('the compare sheet flags a price older than three days and leaving it to the plan sets no shop', async ({
  page,
}) => {
  await page.clock.setFixedTime(new Date('2026-11-12T10:00:00Z'));
  await signedIn(page);
  const posted: Posted[] = [];
  await page.route('**/api/list', route => route.fulfill({json: {items: []}}));
  await page.route('**/api/list/items', async route => {
    const body = route.request().postDataJSON() as Posted;
    posted.push(body);
    await route.fulfill({
      status: 201,
      json: {
        id: 'new-1',
        text: 'Whole milk 2L',
        checked: false,
        addedAt: '2026-11-12T10:00:00Z',
        addedBy: {id: 'u1', name: 'Anna'},
        checkedAt: null,
        checkedBy: null,
        productId: body.productId,
        store: body.store,
      },
    });
  });

  await page.goto('/shelf');
  await page
    .locator('bk-browse-sheet [data-testid="aisle"] bk-shelf-card')
    .filter({hasText: 'Whole milk 2L'})
    .getByRole('button', {name: 'Details of Whole milk 2L'})
    .click();

  const rows = page
    .locator('bk-compare-sheet cmn-list-section')
    .first()
    .locator('cmn-list-item-row');
  await expect(rows.nth(1)).toContainText('Old price');
  await expect(rows.nth(1)).toContainText('Seen 5 Nov');
  await expect(rows.nth(2)).toContainText('Old price');

  await rows.nth(0).locator('button').click();
  await expect(page.locator('bk-compare-sheet')).toHaveCount(0);
  expect(posted).toEqual([{productId: 'p1', store: null}]);
});

test('the compare sheet says "No page there" for a shop that does not list the product', async ({
  page,
}) => {
  await page.clock.setFixedTime(new Date('2026-11-06T10:00:00Z'));
  await signedIn(page);
  await page.route('**/api/list', route => route.fulfill({json: {items: []}}));

  await page.goto('/shelf');
  await page
    .locator('bk-browse-sheet [data-testid="aisle"] bk-shelf-card')
    .filter({hasText: 'Brennans sliced pan'})
    .getByRole('button', {name: 'Details of Brennans sliced pan'})
    .click();

  const rows = page
    .locator('bk-compare-sheet cmn-list-section')
    .first()
    .locator('cmn-list-item-row');
  await expect(rows).toHaveCount(3);
  await expect(rows.nth(1)).toContainText('Lidl');
  await expect(rows.nth(1)).not.toContainText('No page there');
  await expect(rows.nth(2)).toContainText('Aldi');
  await expect(rows.nth(2)).toContainText('No page there');
});
