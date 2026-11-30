import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { completeSweep, postCatalogBatch, reportBlockedSweep, type CloseOutcome, type PostOutcome } from '../src/ingest.ts';
import { catalogDue, CATALOG_EVERY_DAYS, sweepCompleted } from '../src/sweep/due.ts';
import { sweepStore, MAX_CONSECUTIVE_UNREADABLE, type SweepDeps } from '../src/sweep/sweep.ts';
import { parseTescoListing, tescoLane, tescoListingUrl, tescoProduct } from '../src/sweep/tesco.ts';
import type { CatalogItem } from '../src/sweep/types.ts';
import { summarizeCatalog } from '../src/schedule.ts';
import type { Page, StoreId } from '../src/types.ts';
import { parseRunArgs } from '../src/worklist.ts';
import { fixture } from './support.ts';

const ROOT = 'https://www.tesco.ie/groceries/en-IE/shop';
const MILK = 'https://www.tesco.ie/groceries/en-IE/shop/fresh-food/milk/all';

const ok = (html: string): Page => ({ status: 200, html });
const denied: Page = { status: 200, html: fixture('akamai-access-denied.html') };

// ---- the lane's reading of a page ----------------------------------------------------------------------------

test('a listing page gives its products with the page category, and only shop aisles and the next page to walk on to', () => {
  const listing = parseTescoListing(fixture('tesco-listing-page.html'), `${MILK}?page=1`);
  assert.ok(listing);
  assert.deepEqual(
    listing.items.map((i) => [i.externalId, i.url, i.name, i.price, i.inStock, i.category]),
    [
      ['900000101', 'https://www.tesco.ie/groceries/en-IE/products/900000101', 'Test Dairy Whole Milk 2L', 2.15, true, 'Fresh Food > Milk'],
      ['900000102', 'https://www.tesco.ie/groceries/en-IE/products/900000102', 'Test Dairy Semi Skimmed Milk 1L', 1.29, false, 'Fresh Food > Milk'],
      ['900000104', 'https://www.tesco.ie/groceries/en-IE/products/900000104', 'Test Dairy Milk With No Price 500ml', undefined, undefined, 'Fresh Food > Milk'],
    ],
  );
  assert.equal(listing.items[0]?.brand, 'Test Dairy');
  assert.equal(listing.items[0]?.barcode, '5900000001001');
  assert.equal(listing.items[0]?.imageUrl, 'https://images.example.test/tesco/900000101.jpg');
  assert.equal(listing.items[1]?.brand, 'Test Dairy');
  assert.equal(listing.items[1]?.barcode, undefined, 'a barcode that is not digits is never sent');
  // The next page first, then aisles; product pages, other hosts and the help page are not walked, query and fragment are dropped.
  assert.deepEqual(listing.links, [
    `${MILK}?page=2`,
    'https://www.tesco.ie/groceries/en-IE/shop/fresh-food/cream/all',
    'https://www.tesco.ie/shop/en-IE/shop/bakery/all',
  ]);
});

test('an aisle-only page walks on, a page with neither products nor aisles is not understood', () => {
  const aisles = parseTescoListing(fixture('tesco-listing-aisles.html'), ROOT);
  assert.deepEqual(aisles?.items, []);
  assert.equal(aisles?.links.length, 2);
  assert.equal(parseTescoListing(fixture('tesco-listing-empty.html'), ROOT), undefined);
});

test('product and aisle addresses: both /shop and /groceries forms, the shop host only, one canonical product address', () => {
  assert.deepEqual(tescoProduct('https://www.tesco.ie/shop/en-IE/products/254317390'), { id: '254317390', url: 'https://www.tesco.ie/groceries/en-IE/products/254317390' });
  assert.equal(tescoProduct('http://www.tesco.ie/groceries/en-IE/products/254317390'), undefined);
  assert.equal(tescoProduct('https://evil.example/groceries/en-IE/products/254317390'), undefined);
  assert.equal(tescoProduct('https://www.tesco.ie/groceries/en-IE/products/abc'), undefined);
  assert.equal(tescoListingUrl('https://www.tesco.ie/groceries/en-IE/shop/a/b?page=3&x=1#y'), 'https://www.tesco.ie/groceries/en-IE/shop/a/b?page=3');
  assert.equal(tescoListingUrl('https://www.tesco.ie/groceries/en-IE/products/254317390'), undefined);
  assert.equal(tescoListingUrl('https://www.tesco.ie/groceries/en-IE/shop/a?page=../../x'), 'https://www.tesco.ie/groceries/en-IE/shop/a');
});

// ---- the walk ------------------------------------------------------------------------------------------------

function harness(pages: Record<string, Page | Error>, overrides: Partial<SweepDeps> = {}) {
  let clock = 1_000_000;
  const loads: { url: string; at: number }[] = [];
  const posts: { store: StoreId; items: CatalogItem[] }[] = [];
  const calls: string[] = [];
  const closes: { seen: number; startedAt: string }[] = [];
  const blocks: { reason: string; startedAt: string }[] = [];
  const deps: SweepDeps = {
    now: () => clock,
    sleep: async (ms) => {
      clock += ms;
    },
    log: () => undefined,
    load: async (url) => {
      loads.push({ url, at: clock });
      calls.push(`load ${url}`);
      clock += 300;
      const page = pages[url];
      if (page instanceof Error) {
        throw page;
      }
      return page ?? { status: 404, html: '<html><title>Not found</title></html>' };
    },
    post: async (store, items) => {
      calls.push(`post ${items.length}`);
      posts.push({ store, items });
      return { status: 200, accepted: items.length, rejected: [] } satisfies PostOutcome;
    },
    complete: async (_store, seen, startedAt) => {
      calls.push('complete');
      closes.push({ seen, startedAt });
      return { status: 200, closed: { outcome: 'Ok', guarded: false, discontinued: 0 } } satisfies CloseOutcome;
    },
    reportBlocked: async (_store, startedAt, reason) => {
      calls.push('blocked');
      blocks.push({ reason, startedAt });
      return { status: 200 };
    },
    ...overrides,
  };
  return { deps, loads, posts, calls, closes, blocks };
}

const site: Record<string, Page> = {
  [ROOT]: ok(fixture('tesco-listing-aisles.html')),
  [MILK]: ok(fixture('tesco-listing-page.html')),
  [`${MILK}?page=2`]: ok(fixture('tesco-listing-page-2.html')),
  'https://www.tesco.ie/groceries/en-IE/shop/fresh-food/cream/all': ok(fixture('tesco-listing-page-2.html')),
  'https://www.tesco.ie/shop/en-IE/shop/bakery/all': ok(fixture('tesco-listing-page-2.html')),
};

test('the walk goes aisle by aisle, one page at a time at least 5 seconds apart, posts what it read once and closes with the distinct count', async () => {
  const { deps, loads, posts, calls, closes } = harness(site);
  const report = await sweepStore(tescoLane, deps);

  assert.deepEqual(
    loads.map((l) => l.url),
    [ROOT, MILK, `${MILK}?page=2`, 'https://www.tesco.ie/shop/en-IE/shop/bakery/all', 'https://www.tesco.ie/groceries/en-IE/shop/fresh-food/cream/all'],
  );
  const gaps = loads.slice(1).map((l, i) => l.at - (loads[i]?.at ?? 0));
  assert.ok(gaps.every((gap) => gap >= 5_000), `gaps ${gaps}`);
  // 900000101 is on three pages and 105 on three: each product is posted once.
  assert.equal(posts.length, 1);
  assert.deepEqual(posts[0]?.items.map((i) => i.externalId), ['900000101', '900000102', '900000104', '900000105']);
  assert.equal(report.listed, 4);
  assert.equal(report.pages, 5);
  assert.equal(report.posted.accepted, 4);
  assert.deepEqual(closes.map((c) => c.seen), [4]);
  assert.deepEqual(report.closed, { outcome: 'Ok', guarded: false, discontinued: 0 });
  assert.equal(calls.at(-1), 'complete');
  assert.equal(report.blocked, undefined);
  assert.ok(sweepCompleted(report));
});

test('a shop that refuses the very first page stops there: nothing posted, nothing closed, the refusal is recorded as a stalled row', async () => {
  const { deps, loads, posts, calls, blocks } = harness({ [ROOT]: denied });
  const report = await sweepStore(tescoLane, deps);

  assert.equal(loads.length, 1, 'no second page is asked');
  assert.deepEqual(posts, []);
  assert.deepEqual(calls, [`load ${ROOT}`, 'blocked']);
  assert.match(blocks[0]?.reason ?? '', /Access Denied/);
  assert.equal(report.blocked?.recorded, true);
  assert.equal(report.blocked?.notAsked, 0);
  assert.equal(report.closed, undefined);
  assert.ok(!sweepCompleted(report));
});

test('a refusal part way posts what was read first, never closes the sweep, and says how many pages were not asked', async () => {
  const forbidden: Page = { status: 403, html: '<html><title>Forbidden</title></html>' };
  const { deps, loads, posts, calls } = harness({ ...site, [`${MILK}?page=2`]: forbidden });
  const report = await sweepStore(tescoLane, deps);

  assert.equal(loads.length, 3);
  assert.deepEqual(posts[0]?.items.map((i) => i.externalId), ['900000101', '900000102', '900000104']);
  assert.deepEqual(calls.filter((c) => !c.startsWith('load')), ['post 3', 'blocked']);
  assert.equal(report.blocked?.why, 'HTTP 403');
  assert.equal(report.blocked?.notAsked, 2);
  assert.equal(report.listed, 3);
});

test('a refusal that basket cannot be told about is reported as not recorded, not hidden', async () => {
  const { deps } = harness({ [ROOT]: denied }, { reportBlocked: async () => ({ status: 500, error: 'HTTP 500' }) });
  const report = await sweepStore(tescoLane, deps);

  assert.equal(report.blocked?.recorded, false);
  assert.equal(report.blocked?.recordError, 'HTTP 500');
  assert.match(summarizeCatalog([report]), /BLOCKED .* stalled row NOT recorded \(HTTP 500\)/);
});

test('a page that will not load or is not understood is counted and skipped; the walk goes on', async () => {
  const { deps } = harness({
    ...site,
    [`${MILK}?page=2`]: new Error('timeout'),
    'https://www.tesco.ie/groceries/en-IE/shop/fresh-food/cream/all': ok(fixture('tesco-listing-empty.html')),
  });
  const report = await sweepStore(tescoLane, deps);

  assert.equal(report.pages, 5);
  assert.equal(report.unreadableCount, 2);
  assert.match(report.unreadable[0]?.why ?? '', /did not load: timeout/);
  assert.match(report.unreadable[1]?.why ?? '', /no products or categories/);
  assert.equal(report.listed, 4);
  assert.equal(report.blocked, undefined);
});

test('a shop whose pages cannot be read at all is given up on after ten in a row, and the sweep is still closed so basket records it failed', async () => {
  const seeds = Object.fromEntries(Array.from({ length: 30 }, (_, n) => [`https://www.tesco.ie/groceries/en-IE/shop/a${n}`, ok(fixture('tesco-listing-empty.html'))]));
  const lane = { ...tescoLane, seeds: Object.keys(seeds) };
  const { deps, loads, closes } = harness(seeds);
  const report = await sweepStore(lane, deps);

  assert.equal(loads.length, MAX_CONSECUTIVE_UNREADABLE);
  assert.equal(report.gaveUp, true);
  assert.deepEqual(closes.map((c) => c.seen), [0]);
  assert.ok(!sweepCompleted(report));
});

test('a batch the server refuses ends the shop for the run and is reported; the sweep is not closed', async () => {
  const { deps, calls } = harness(site, { post: async () => ({ status: 429, accepted: 0, rejected: [], error: 'rate_limited' }) });
  const report = await sweepStore(tescoLane, deps);

  assert.match(report.posted.error ?? '', /429 rate_limited/);
  assert.ok(!calls.includes('complete'));
  assert.ok(!sweepCompleted(report));
});

test('products go out in batches of at most 200 as the walk goes, not all at the end', async () => {
  const many = (page: number): string =>
    `<html><script type="application/ld+json">${JSON.stringify({
      '@type': 'ItemList',
      itemListElement: Array.from({ length: 150 }, (_, n) => ({ '@type': 'Product', name: `P ${page}-${n}`, url: `https://www.tesco.ie/groceries/en-IE/products/${1000000 + page * 1000 + n}`, offers: { price: 1.5 } })),
    })}</script><link rel="next" href="/groceries/en-IE/shop/x?page=${page + 1}"></html>`;
  const { deps, posts, calls } = harness({
    [ROOT]: ok(many(1)),
    'https://www.tesco.ie/groceries/en-IE/shop/x?page=2': ok(many(2)),
    'https://www.tesco.ie/groceries/en-IE/shop/x?page=3': ok(many(3).replace(/<link[^>]*>/, '')),
  });
  const report = await sweepStore(tescoLane, deps);

  assert.deepEqual(posts.map((p) => p.items.length), [200, 200, 50]);
  assert.equal(report.listed, 450);
  assert.ok(calls.indexOf('post 200') < calls.lastIndexOf('load https://www.tesco.ie/groceries/en-IE/shop/x?page=3'));
});

// ---- the doors -----------------------------------------------------------------------------------------------

function stub(status: number, body: unknown) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetchImpl = (async (url: URL, init: RequestInit) => {
    calls.push({ url: String(url), init });
    return new Response(JSON.stringify(body), { status });
  }) as unknown as typeof fetch;
  return { calls, fetchImpl };
}

test('catalog products go to /api/ingest/catalog as {store, items} with the bearer token; per-item reasons are returned', async () => {
  const { calls, fetchImpl } = stub(200, { accepted: 1, rejected: 1, results: [{ index: 0, accepted: true, reason: null }, { index: 1, accepted: false, reason: 'no_name' }] });
  const item: CatalogItem = { externalId: '900000101', url: 'https://www.tesco.ie/groceries/en-IE/products/900000101', name: 'Test Milk' };
  const outcome = await postCatalogBatch('https://basket.example.com', 'bsk_secret', 'tesco', [item, item], fetchImpl);

  assert.equal(calls[0]?.url, 'https://basket.example.com/api/ingest/catalog');
  assert.equal((calls[0]?.init.headers as Record<string, string>)['authorization'], 'Bearer bsk_secret');
  assert.deepEqual(JSON.parse(String(calls[0]?.init.body)), { store: 'tesco', items: [item, item] });
  assert.deepEqual(outcome, { status: 200, accepted: 1, rejected: [{ index: 1, accepted: false, reason: 'no_name' }] });
});

test('a whole-batch refusal (401, 429, store_not_ingested) carries what the server said', async () => {
  const refused = await postCatalogBatch('https://b.example', 'bsk_x', 'tesco', [], stub(429, { error: 'rate_limited' }).fetchImpl);
  assert.equal(refused.error, 'rate_limited');
});

test('closing a sweep posts {store, seen, startedAt} to /complete and reads the outcome and the guard', async () => {
  const { calls, fetchImpl } = stub(200, { store: 'tesco', seen: 4, previousLive: 100, discontinued: 0, guarded: true, outcome: 'Partial' });
  const closed = await completeSweep('https://basket.example.com', 'bsk_x', 'tesco', 4, '2026-11-30T10:00:00.000Z', fetchImpl);

  assert.equal(calls[0]?.url, 'https://basket.example.com/api/ingest/catalog/complete');
  assert.deepEqual(JSON.parse(String(calls[0]?.init.body)), { store: 'tesco', seen: 4, startedAt: '2026-11-30T10:00:00.000Z' });
  assert.deepEqual(closed, { status: 200, closed: { outcome: 'Partial', guarded: true, discontinued: 0 } });
  assert.equal((await completeSweep('https://b.example', 'bsk_x', 'tesco', 1, 'x', stub(400, { error: 'batch_invalid', message: 'no' }).fetchImpl)).error, 'batch_invalid: no');
});

test('a refused sweep is reported to /api/ingest/catalog/blocked with the reason and no secret', async () => {
  const { calls, fetchImpl } = stub(200, { store: 'tesco', listed: 0, live: 0 });
  const told = await reportBlockedSweep('https://basket.example.com', 'bsk_secret', 'tesco', '2026-11-30T10:00:00.000Z', 'HTTP 403', fetchImpl);

  assert.equal(calls[0]?.url, 'https://basket.example.com/api/ingest/catalog/blocked');
  assert.deepEqual(JSON.parse(String(calls[0]?.init.body)), { store: 'tesco', startedAt: '2026-11-30T10:00:00.000Z', reason: 'HTTP 403' });
  assert.ok(!String(calls[0]?.init.body).includes('bsk_secret'));
  assert.deepEqual(told, { status: 200 });
  assert.equal((await reportBlockedSweep('https://b.example', 'bsk_x', 'tesco', 'x', 'y', stub(422, { error: 'store_not_ingested' }).fetchImpl)).error, 'store_not_ingested');
});

test('the item the reader posts uses only fields the backend contract fixture knows', () => {
  const contract = JSON.parse(readFileSync(new URL('../../backend/tests/Basket.Tests/Fixtures/catalog-batch.json', import.meta.url), 'utf8')) as { items: Record<string, unknown>[] };
  const wire = new Set(['externalId', 'url', 'name', 'brand', 'sizeText', 'unitPrice', 'unitPriceBasis', 'barcode', 'category', 'imageUrl', 'price', 'wasPrice', 'loyaltyPrice', 'loyaltyScheme', 'promoText', 'validFrom', 'validUntil', 'inStock']);
  const known = new Set(contract.items.flatMap((item) => Object.keys(item)));
  assert.ok([...known].every((key) => wire.has(key)), `fixture keys ${[...known]}`);
  const listing = parseTescoListing(fixture('tesco-listing-page.html'), MILK);
  assert.ok(listing?.items.every((item) => Object.keys(item).every((key) => wire.has(key))));
});

// ---- the weekly gate, the arguments and the line -------------------------------------------------------------

test('a catalog is due when it was never swept or its last completed sweep is a week old; a sooner one is not', () => {
  assert.equal(catalogDue(undefined, '2026-11-30'), true);
  assert.equal(catalogDue('garbage', '2026-11-30'), true);
  assert.equal(catalogDue('2026-11-30', '2026-11-30'), false);
  assert.equal(catalogDue('2026-11-24', '2026-11-30'), false);
  assert.equal(catalogDue('2026-11-23', '2026-11-30'), true);
  assert.equal(CATALOG_EVERY_DAYS, 7);
  assert.equal(catalogDue('2026-12-05', '2026-11-30'), true, 'a stamp from the future is not trusted');
});

test('only a closed Ok sweep that listed products is stamped; a short or refused one is asked again tomorrow', () => {
  const base = { listed: 10, posted: {}, closed: { outcome: 'Ok' } };
  assert.equal(sweepCompleted(base), true);
  assert.equal(sweepCompleted({ ...base, closed: { outcome: 'Partial' } }), false);
  assert.equal(sweepCompleted({ ...base, blocked: {} }), false);
  assert.equal(sweepCompleted({ ...base, listed: 0 }), false);
  assert.equal(sweepCompleted({ ...base, closed: undefined }), false);
});

test('--shelf and --catalog pick a half of the run, --store narrows either, and nothing else is accepted', () => {
  assert.deepEqual(parseRunArgs([]), { store: undefined, lane: 'both' });
  assert.deepEqual(parseRunArgs(['--catalog']), { store: undefined, lane: 'catalog' });
  assert.deepEqual(parseRunArgs(['--shelf', '--store', 'dunnes']), { store: 'dunnes', lane: 'shelf' });
  assert.deepEqual(parseRunArgs(['--', '--catalog', '--store=tesco']), { store: 'tesco', lane: 'catalog' });
  assert.throws(() => parseRunArgs(['--shelf', '--catalog']), /Usage/);
  assert.throws(() => parseRunArgs(['--store', 'aldi']), /Usage/);
});

test('the daily line names a refused catalog as BLOCKED with the stalled row, and a clean walk by its numbers', () => {
  const base = { store: 'tesco' as const, startedAt: 'x', pages: 1, listed: 0, unreadable: [], unreadableCount: 0, posted: { batches: 0, accepted: 0, rejected: {} } };
  assert.equal(
    summarizeCatalog([{ ...base, blocked: { url: 'u', why: 'challenge page "Access Denied"', notAsked: 0, recorded: true } }]),
    'tesco catalog BLOCKED (challenge page "Access Denied") after 1 page, 0 products read, stalled row recorded',
  );
  assert.equal(
    summarizeCatalog([{ ...base, pages: 12, listed: 300, posted: { batches: 2, accepted: 298, rejected: { duplicate: 2 } }, closed: { outcome: 'Ok', guarded: false, discontinued: 3 } }]),
    'tesco catalog 300 products in 12 pages, 298 accepted, closed ok, 2 rejected',
  );
});
