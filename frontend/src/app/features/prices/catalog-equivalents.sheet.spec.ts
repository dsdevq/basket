import {signal} from '@angular/core';
import {type ComponentFixture, TestBed} from '@angular/core/testing';
import {CMN_DRAWER_DATA} from '@lifekit-hq/ui';

import {CatalogApi} from '../catalog/catalog.api';
import type {
  CatalogEquivalentItem,
  CatalogEquivalents,
  CatalogItem,
} from '../catalog/catalog.model';
import {CatalogEquivalentsSheetComponent} from './catalog-equivalents.sheet';
import type {StoreId, StoreStatus} from './prices.model';
import {PricesStore} from './prices.store';

async function settle(fixture: ComponentFixture<unknown>): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0));
  fixture.detectChanges();
}

function item(store: StoreId, storeName: string, name: string, best: number): CatalogItem {
  return {
    id: `${store}-1`,
    store,
    storeName,
    name,
    brand: null,
    sizeText: '2 L',
    unitPrice: null,
    unitPriceBasis: null,
    imageUrl: null,
    url: `https://${store}.example.test/p/1`,
    price: {
      observedOn: '2026-11-30',
      state: 'current',
      price: best,
      wasPrice: null,
      loyaltyPrice: null,
      loyaltyScheme: null,
      promoText: null,
      validFrom: null,
      validUntil: null,
      best,
      inStock: true,
    },
    lastSeenAt: '2026-11-30T03:00:00+00:00',
  };
}

const own: CatalogEquivalentItem = {
  item: item('aldi', 'Aldi', 'Test Dairy Whole Milk', 1.99),
  basis: null,
  score: null,
  comparison: {unit: 'l', pack: '2 l', unitPrice: 1, difference: null, flags: []},
};

const tescoMatch: CatalogEquivalentItem = {
  item: item('tesco', 'Tesco', 'Test Dairy Whole Milk 2L', 2.15),
  basis: 'name_size',
  score: 80,
  comparison: {unit: 'l', pack: '2 l', unitPrice: 1.08, difference: 0.08, flags: []},
};

const ANSWER: CatalogEquivalents = {
  product: own,
  reason: null,
  stores: [
    {store: 'lidl', storeName: 'Lidl', items: []},
    {store: 'tesco', storeName: 'Tesco', items: [tescoMatch]},
    {store: 'dunnes', storeName: 'Dunnes', items: []},
  ],
};

function status(store: StoreId, live: number): StoreStatus {
  return {
    store,
    name: store,
    readBy: 'pc',
    lastRun: null,
    catalog: {
      state: 'fresh',
      staleAfterDays: 9,
      lastSweep: null,
      lastOkAt: null,
      live,
      discontinued: 0,
      discontinuedOnShelf: 0,
      shrunk: null,
    },
  };
}

async function render(equivalents: Promise<CatalogEquivalents>) {
  const api = {equivalents: vi.fn().mockReturnValue(equivalents)};
  TestBed.configureTestingModule({
    providers: [
      {provide: CatalogApi, useValue: api},
      {
        provide: PricesStore,
        useValue: {
          stores: signal([status('tesco', 1200), status('dunnes', 0), status('lidl', 800)]),
        },
      },
      {
        provide: CMN_DRAWER_DATA,
        useValue: {productName: 'Milk', catalogId: 'c-aldi', storeName: 'Aldi'},
      },
    ],
  });
  const fixture = TestBed.createComponent(CatalogEquivalentsSheetComponent);
  fixture.detectChanges();
  await settle(fixture);
  return {api, host: fixture.nativeElement as HTMLElement};
}

describe('CatalogEquivalentsSheetComponent', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('looks the product up from the catalog row it was opened with and shows its page and the other shops’ matches per unit', async () => {
    const {api, host} = await render(Promise.resolve(ANSWER));

    expect(api.equivalents).toHaveBeenCalledWith('c-aldi');
    const text = host.textContent ?? '';
    expect(text).toContain('Your page at Aldi');
    expect(text).toContain('Test Dairy Whole Milk');
    expect(text).toContain('€1.99');
    expect(text).toContain('Tesco');
    expect(text).toContain('Test Dairy Whole Milk 2L');
    expect(text).toContain('€2.15');
    expect(text).toContain('€1.08 / l · 2 l · €0.08 / l dearer');
  });

  it('says why a shop shows nothing: an empty catalog is not the same as no equivalent', async () => {
    const {host} = await render(Promise.resolve(ANSWER));

    const text = host.textContent ?? '';
    expect(text).toContain('Its catalog has no products yet, so nothing can match');
    expect(text).toContain('No catalog');
    expect(text).toContain('Nothing in this catalog matches yet');
  });

  it('does not claim there are no equivalents when nothing could be looked up', async () => {
    const {host} = await render(
      Promise.resolve({...ANSWER, reason: 'no_size_or_barcode' as const, stores: []})
    );

    expect(host.querySelector('[data-testid="equivalents-no-lookup"]')).not.toBeNull();
    expect(host.textContent).not.toContain('Nothing in this catalog');
  });

  it('says so when the catalogs did not load', async () => {
    const {host} = await render(Promise.reject(new Error('offline')));

    expect(host.querySelector('[data-testid="equivalents-error"]')).not.toBeNull();
  });
});
