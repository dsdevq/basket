import {expect, test} from '@playwright/test';

import {PRODUCTS, signedIn} from './support/screens';

// BASK-34 part list-questions: the household answers an Aldi match question from the List, the page they open most.
// Whole milk 2L (p1, bought on 4 trips) and the sliced pan (p2, 3 trips) each wait on one Aldi suggestion. The stand-in API
// drops a product's suggestion once it is answered, so what the page posts is what the next load shows.

test.use({viewport: {width: 390, height: 844}, hasTouch: true, isMobile: true});

const SUGGESTION = (id: string, product: string) => ({
  id,
  store: 'aldi',
  url: `https://www.aldi.ie/product/${product}`,
  title: `Aldi ${product}`,
  barcode: null,
  basis: 'name_size',
  score: 90,
});

test('answer the Aldi question on the List, and the sheet moves to the next product', async ({
  page,
}) => {
  await signedIn(page);
  const waiting = new Set(['p1', 'p2']);
  const confirmed: string[] = [];
  await page.route('**/api/products', route =>
    route.fulfill({
      json: {
        ...PRODUCTS,
        products: PRODUCTS.products.map(product => ({
          ...product,
          stores: product.stores.map(shop =>
            shop.store === 'aldi' && waiting.has(product.id) ? {...shop, candidates: 1} : shop
          ),
        })),
      },
    })
  );
  await page.route('**/api/products/*/candidates', route => {
    const id = route.request().url().split('/').at(-2) ?? '';
    return route.fulfill({json: {candidates: [SUGGESTION(`c-${id}`, id)]}});
  });
  await page.route('**/api/products/*/candidates/*/confirm', route => {
    const [, id = '', candidate = ''] =
      new URL(route.request().url()).pathname.match(/products\/([^/]+)\/candidates\/([^/]+)\//) ??
      [];
    confirmed.push(candidate);
    waiting.delete(id);
    return route.fulfill({
      json: {
        url: 'https://www.aldi.ie/x',
        title: null,
        checkedAt: null,
        error: null,
        imageUrl: null,
      },
    });
  });

  await page.goto('/list');
  const toCheck = page.getByTestId('to-check');
  await expect(toCheck).toContainText('Whole milk 2L');
  await expect(toCheck).toContainText('Same product at Aldi?');
  await expect(toCheck).toContainText('2 products wait');

  await toCheck.getByRole('button').first().click();
  const sheet = page.locator('bk-match-sheet');
  await expect(sheet).toContainText('Is this the same as Whole milk 2L?');
  await sheet.getByRole('button', {name: 'Yes, same product'}).click();

  await expect(sheet).toContainText('Is this the same as Brennans sliced pan 800g?');
  await sheet.getByRole('button', {name: 'Yes, same product'}).click();

  await expect(page.getByTestId('to-check')).toHaveCount(0);
  expect(confirmed).toEqual(['c-p1', 'c-p2']);
  await expect(page).toHaveURL(/\/list$/);
});
