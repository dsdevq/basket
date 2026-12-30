import {type ComponentFixture, TestBed} from '@angular/core/testing';
import {CmnDrawerService, ToastService} from '@lifekit-hq/ui';

import {SessionStore} from '../../core/auth/session.store';
import {HabitsApi} from '../habits/habits.api';
import type {Habit} from '../habits/habits.model';
import {ListApi} from '../list/list.api';
import type {ListItem} from '../list/list.model';
import {PricesApi} from '../prices/prices.api';
import type {Price, Product, ProductStore, StoreId} from '../prices/prices.model';
import {BrowseSheetComponent} from './browse.sheet';

function price(best: number): Price {
  return {
    observedOn: '2026-11-05',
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
  };
}

function entry(store: StoreId, best: number | null, imageUrl: string | null = null): ProductStore {
  return {
    store,
    name: store[0]?.toUpperCase() + store.slice(1),
    listing:
      best === null
        ? null
        : {
            url: `https://example.test/${store}`,
            title: null,
            checkedAt: null,
            error: null,
            imageUrl,
          },
    price: best === null ? null : price(best),
    lastPaid: null,
  };
}

function product(
  id: string,
  name: string,
  prices: {lidl?: number; aldi?: number},
  extra: Partial<Product> = {},
  imageUrl: string | null = null
): Product {
  return {
    id,
    name,
    stores: [
      entry('lidl', prices.lidl ?? null, imageUrl),
      entry('aldi', prices.aldi ?? null, imageUrl),
    ],
    ...extra,
  };
}

const PRODUCTS = [
  product(
    'milk',
    'Whole milk 2L',
    {lidl: 1.29, aldi: 1.19},
    {aliases: [{id: 'a1', text: 'Молоко'}]}
  ),
  product('bread', 'Sliced pan', {lidl: 1.0, aldi: 1.85}),
  product('butter', 'Butter', {lidl: 2.35}),
  product('eggs', 'Eggs', {aldi: 2.5}, {aliases: [{id: 'a2', text: 'Яйця'}]}),
];

function line(id: string, productId: string, store: StoreId | null): ListItem {
  return {
    id,
    text: productId,
    checked: false,
    addedAt: '2026-11-03T10:00:00Z',
    addedBy: {id: 'u1', name: 'Anna'},
    checkedAt: null,
    checkedBy: null,
    productId,
    store,
    imageUrl: null,
    boughtStore: null,
    quantity: null,
    note: null,
    unavailable: false,
    unavailableStore: null,
  };
}

async function settle(fixture: ComponentFixture<unknown>): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0));
  fixture.detectChanges();
  await Promise.resolve();
  fixture.detectChanges();
}

function habit(productId: string, boughtIn: number, usual: boolean, recent = true): Habit {
  return {
    productId,
    name: productId,
    boughtIn,
    lastBoughtAt: '2026-11-05T12:00:00Z',
    usual,
    recent,
  };
}

const HABITS: Habit[] = [habit('eggs', 5, true), habit('milk', 2, true), habit('butter', 1, false)];

async function render(
  items: ListItem[] = [],
  products: Product[] = PRODUCTS,
  loads = true,
  habits: Habit[] = HABITS
) {
  const listApi = {
    items: vi.fn().mockResolvedValue(items),
    add: vi.fn().mockImplementation((text: string) => Promise.resolve(line('typed', text, null))),
    addProduct: vi
      .fn()
      .mockImplementation((productId: string, store: StoreId | null) =>
        Promise.resolve(line(`new-${productId}-${store}`, productId, store))
      ),
  };
  const pricesApi = {
    all: loads
      ? vi.fn().mockResolvedValue({products, stores: []})
      : vi.fn().mockRejectedValue(new Error('offline')),
  };
  TestBed.configureTestingModule({
    providers: [
      {provide: ListApi, useValue: listApi},
      {provide: PricesApi, useValue: pricesApi},
      {provide: HabitsApi, useValue: {all: vi.fn().mockResolvedValue(habits)}},
      {provide: ToastService, useValue: {error: vi.fn(), info: vi.fn(), success: vi.fn()}},
      {
        provide: SessionStore,
        useValue: {user: () => ({id: 'u1', displayName: 'Anna', role: 'owner'})},
      },
    ],
  });
  const fixture = TestBed.createComponent(BrowseSheetComponent);
  fixture.detectChanges();
  await settle(fixture);
  const host = fixture.nativeElement as HTMLElement;
  const text = (el: Element | null | undefined) =>
    (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
  return {
    fixture,
    host,
    listApi,
    pricesApi,
    text,
    cards: (within: ParentNode = host) =>
      Array.from(within.querySelectorAll('bk-shelf-card')).map(card => text(card)),
    chip: async () => {
      (host.querySelector('cmn-chip button') as HTMLElement).click();
      await settle(fixture);
    },
    type: async (value: string) => {
      const input = host.querySelector('cmn-input input') as HTMLInputElement;
      input.value = value;
      input.dispatchEvent(new Event('input', {bubbles: true}));
      await settle(fixture);
    },
    submit: async () => {
      (host.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
      await settle(fixture);
    },
    tapIn: async (selector: string, index: number) => {
      (
        host.querySelectorAll(`${selector} bk-shelf-card cmn-selectable-card button`)[
          index
        ] as HTMLButtonElement
      ).click();
      await settle(fixture);
    },
  };
}

afterEach(() => {
  TestBed.resetTestingModule();
});

// BASK-91 shelf answer: the Shelf folds into the List as Browse; its rules (tap adds, one line per product and shop, the
// cheaper filter adds at the second shop) are BASK-52's, kept.
describe('BrowseSheetComponent', () => {
  it('shows Usually bought as tiles, the other recent buys in a sideways row, and every product under its aisle', async () => {
    const {host, cards} = await render();

    expect(cards(host.querySelector('[data-testid="usual"]') as Element)).toHaveLength(2);
    expect(cards(host.querySelector('[data-testid="recent"]') as Element)).toHaveLength(1);
    expect(host.querySelectorAll('[data-testid="aisle"]')).toHaveLength(1);
    expect(host.querySelector('[data-testid="aisle"]')?.textContent).toContain('Other');
  });

  it('names a tile by the household saved name with the shop name under it, and by the shop alone otherwise', async () => {
    const {host} = await render();

    const [butter, , bread, milk] = Array.from(
      host.querySelectorAll('[data-testid="aisle"] bk-shelf-card')
    );
    expect(milk?.querySelector('.line-clamp-2')?.textContent?.trim()).toBe('Молоко');
    expect(milk?.querySelector('.line-clamp-1')?.textContent?.trim()).toBe('Whole milk 2L');
    expect(bread?.querySelector('.line-clamp-2')?.textContent?.trim()).toBe('Sliced pan');
    expect(bread?.querySelector('.line-clamp-1')).toBeNull();
    expect(butter?.querySelector('.line-clamp-2')?.textContent?.trim()).toBe('Butter');
  });

  it('shows both shops prices on a tile and marks the cheaper one', async () => {
    const {host, text} = await render();

    const [butter, , , milk] = Array.from(
      host.querySelectorAll('[data-testid="aisle"] bk-shelf-card')
    );
    const spans = Array.from(milk?.querySelector('[data-testid="prices"]')?.children ?? []).map(
      el => text(el)
    );
    expect(spans).toEqual(['Lidl €1.29', 'Aldi €1.19Cheaper']);
    expect(butter?.querySelector('[data-testid="prices"]')?.textContent).not.toContain('Cheaper');
  });

  it('keeps only what the second shop sells for less on the Aldi cheaper chip, and says so when nothing is', async () => {
    const {host, cards, chip} = await render();

    await chip();

    expect(host.querySelector('cmn-chip')?.textContent?.trim()).toBe('Aldi cheaper');
    expect(cards(host.querySelector('[data-testid="aisle"]') as Element)).toHaveLength(1);
    expect(cards()[0]).toContain('Whole milk 2L');
  });

  it("searches by the household's own name, the shop's name and a part of either", async () => {
    const {host, cards, type} = await render();

    await type('яйц');
    expect(cards()).toHaveLength(1);
    expect(cards()[0]).toContain('Eggs');

    await type('SLICED');
    expect(cards()).toHaveLength(1);
    expect(cards()[0]).toContain('Sliced pan');

    await type('zzz');
    expect(host.querySelector('[data-testid="browse-empty"]')?.textContent).toContain(
      'Nothing matches'
    );
  });

  it('adds the typed words as a free-text line on Enter', async () => {
    const {listApi, type, submit} = await render();

    await type('birthday candles');
    await submit();

    expect(listApi.add).toHaveBeenCalledTimes(1);
    expect(listApi.add.mock.calls[0]?.[0]).toBe('birthday candles');
  });

  it('shows 24 products and adds 24 more with each Show more', async () => {
    const many = Array.from({length: 50}, (_, i) =>
      product(`p${String(i).padStart(2, '0')}`, `Item ${String(i).padStart(2, '0')}`, {lidl: 1})
    );
    const {host, cards, fixture} = await render([], many, true, []);
    const more = () =>
      Array.from(host.querySelectorAll('cmn-button button')).find(b =>
        b.textContent?.includes('Show more')
      ) as HTMLButtonElement | undefined;

    expect(cards()).toHaveLength(24);
    expect(more()?.textContent).toContain('26 left');

    more()?.click();
    await settle(fixture);
    expect(cards()).toHaveLength(48);

    more()?.click();
    await settle(fixture);
    expect(cards()).toHaveLength(50);
    expect(more()).toBeUndefined();
  });

  it('draws each aisle as a folded section that is open, with its name and count in the summary', async () => {
    const {host} = await render();

    const aisle = host.querySelector('[data-testid="aisle"]') as HTMLDetailsElement;
    expect(aisle.open).toBe(true);
    expect(aisle.querySelector('summary')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Other4');
  });

  it('puts a tapped product on the list with no shop, and a second tap adds nothing', async () => {
    const {fixture, listApi, tapIn, host} = await render();

    await tapIn('[data-testid="aisle"]', 3);
    await tapIn('[data-testid="aisle"]', 3);

    expect(listApi.addProduct).toHaveBeenCalledTimes(1);
    expect(listApi.addProduct).toHaveBeenCalledWith('milk', null);
    fixture.detectChanges();
    const tiles = host.querySelectorAll('[data-testid="aisle"] bk-shelf-card');
    expect(tiles[3]?.textContent).toContain('On the list');
    expect(tiles[2]?.textContent).not.toContain('On the list');
  });

  it('records the second shop on a product picked while the cheaper chip is on', async () => {
    const {listApi, chip, tapIn} = await render();
    await chip();

    await tapIn('[data-testid="aisle"]', 0);

    expect(listApi.addProduct).toHaveBeenCalledWith('milk', 'aldi');
  });

  it('shows a product already waiting at any shop as on the list, and a tap there adds nothing', async () => {
    const {listApi, tapIn, host} = await render([line('x', 'milk', 'aldi')]);

    await tapIn('[data-testid="aisle"]', 3);

    expect(host.querySelectorAll('[data-testid="aisle"] bk-shelf-card')[3]?.textContent).toContain(
      'On the list'
    );
    expect(listApi.addProduct).not.toHaveBeenCalled();
  });

  it('opens the product sheet from the info button on a tile, without putting it on the list', async () => {
    const {listApi, host, fixture} = await render();
    const open = vi.spyOn(TestBed.inject(CmnDrawerService), 'open').mockReturnValue({} as never);

    const buttons = host.querySelectorAll<HTMLButtonElement>(
      '[data-testid="aisle"] bk-shelf-card button[aria-label^="Details of"]'
    );
    buttons[2]?.click();
    await settle(fixture);

    expect(buttons).toHaveLength(4);
    expect(open).toHaveBeenCalledTimes(1);
    expect(open.mock.calls[0]?.[1]).toMatchObject({
      title: 'Sliced pan',
      data: {product: {id: 'bread'}},
      mode: 'sheet',
    });
    expect(listApi.addProduct).not.toHaveBeenCalled();
  });

  it('says there are no products yet', async () => {
    const {host} = await render([], []);

    expect(host.querySelector('[data-testid="browse-empty"]')?.textContent).toContain(
      'No products yet'
    );
  });

  it('says the products did not load when the read fails', async () => {
    const {host} = await render([], [], false);

    expect(host.textContent).toContain('The products did not load');
  });
});
