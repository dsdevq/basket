import {type ComponentFixture, TestBed} from '@angular/core/testing';
import {CmnDrawerService, CmnPullRefreshService, ToastService} from '@lifekit-hq/ui';

import {SessionStore} from '../../core/auth/session.store';
import {HabitsApi} from '../habits/habits.api';
import type {Habit} from '../habits/habits.model';
import {ListApi} from '../list/list.api';
import type {ListItem} from '../list/list.model';
import {PricesApi} from '../prices/prices.api';
import type {Price, Product, ProductStore, StoreId} from '../prices/prices.model';
import {ShelfPage} from './shelf.page';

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

function habit(productId: string, boughtIn: number, usual: boolean): Habit {
  return {productId, name: productId, boughtIn, lastBoughtAt: '2026-11-05T12:00:00Z', usual};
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
  const fixture = TestBed.createComponent(ShelfPage);
  fixture.detectChanges();
  await settle(fixture);
  const host = fixture.nativeElement as HTMLElement;
  return {
    fixture,
    host,
    listApi,
    pricesApi,
    titles: () =>
      Array.from(host.querySelectorAll('bk-shelf-card .line-clamp-2')).map(el =>
        el.textContent?.trim()
      ),
    cards: () =>
      Array.from(host.querySelectorAll('bk-shelf-card')).map(card =>
        (card.textContent ?? '').trim().replace(/\s+/g, ' ')
      ),
    choose: async (label: string) => {
      const chip = Array.from(host.querySelectorAll('cmn-chip button')).find(
        el => el.textContent?.trim() === label
      ) as HTMLElement;
      chip.click();
      await settle(fixture);
    },
    search: async (text: string) => {
      const input = host.querySelector('cmn-search-input input') as HTMLInputElement;
      input.value = text;
      input.dispatchEvent(new Event('input', {bubbles: true}));
      await settle(fixture);
    },
    tap: async (index: number) => {
      (
        host.querySelectorAll('bk-shelf-card cmn-selectable-card button')[
          index
        ] as HTMLButtonElement
      ).click();
      await settle(fixture);
    },
  };
}

describe('ShelfPage', () => {
  it('registers a reload of the shelf, the list and the habits as the pull to refresh of the tab root', async () => {
    const {fixture, listApi, pricesApi} = await render();

    await TestBed.inject(CmnPullRefreshService).refresh();
    await settle(fixture);

    expect(pricesApi.all).toHaveBeenCalledTimes(2);
    expect(listApi.items).toHaveBeenCalledTimes(2);
  });

  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('opens on All with every product as a tile, under the three chips', async () => {
    const {cards, host} = await render();

    expect(cards()).toHaveLength(4);
    expect(Array.from(host.querySelectorAll('cmn-chip')).map(c => c.textContent?.trim())).toEqual([
      'Usually bought',
      'Aldi cheaper',
      'All',
    ]);
  });

  it("names a tile by the household's saved name with the shop's name under it, and by the shop's alone otherwise", async () => {
    const {host} = await render();

    const [milk, bread] = Array.from(host.querySelectorAll('bk-shelf-card'));
    expect(milk?.querySelector('.line-clamp-2')?.textContent?.trim()).toBe('Молоко');
    expect(milk?.querySelector('.line-clamp-1')?.textContent?.trim()).toBe('Whole milk 2L');
    expect(bread?.querySelector('.line-clamp-2')?.textContent?.trim()).toBe('Sliced pan');
    expect(bread?.querySelector('.line-clamp-1')).toBeNull();
  });

  it('shows both shops prices on a tile and marks the cheaper one', async () => {
    const {host} = await render();

    const prices = (card: Element | undefined) => card?.querySelector('[data-testid="prices"]');
    const [milk, , butter] = Array.from(host.querySelectorAll('bk-shelf-card'));
    const spans = Array.from(prices(milk)?.children ?? []).map(el =>
      (el.textContent ?? '').replace(/\s+/g, ' ').trim()
    );
    expect(spans).toEqual(['Lidl €1.29', 'Aldi €1.19Cheaper']);
    expect(prices(butter)?.textContent).not.toContain('Cheaper');
  });

  it('keeps only the usually bought products, most bought first', async () => {
    const {titles, choose} = await render();

    await choose('Usually bought');

    expect(titles()).toEqual(['Яйця', 'Молоко']);
  });

  it('says so when nothing is usual yet', async () => {
    const {host, choose} = await render([], PRODUCTS, true, []);

    await choose('Usually bought');

    expect(host.textContent).toContain('Nothing usual yet');
  });

  it('keeps only what the second shop sells for less', async () => {
    const {cards, choose} = await render();

    await choose('Aldi cheaper');

    expect(cards()).toHaveLength(1);
    expect(cards()[0]).toContain('Whole milk 2L');
  });

  it("searches by the household's own name, the shop's name and a part of either", async () => {
    const {cards, search} = await render();

    await search('яйц');
    expect(cards()).toHaveLength(1);
    expect(cards()[0]).toContain('Eggs');

    await search('SLICED');
    expect(cards()).toHaveLength(1);
    expect(cards()[0]).toContain('Sliced pan');
  });

  it('says nothing matches a search with no result', async () => {
    const {host, search} = await render();

    await search('zzz');

    expect(host.textContent).toContain('Nothing matches');
  });

  it('draws a photo where one is known and the initial letter where it is not', async () => {
    const {host} = await render(
      [],
      [
        product('milk', 'Whole milk 2L', {lidl: 1.29}, {}, 'https://img.test/milk.jpg'),
        product('bread', 'Sliced pan', {lidl: 1}),
      ]
    );

    const cards = Array.from(host.querySelectorAll('bk-shelf-card'));
    expect(cards[0]?.querySelector('img')?.getAttribute('src')).toBe('https://img.test/milk.jpg');
    expect(cards[1]?.querySelector('img')).toBeNull();
    expect(cards[1]?.textContent).toContain('S');
  });

  it('puts a tapped product on the list with no shop, and a second tap adds nothing', async () => {
    const {fixture, listApi, tap, host} = await render();

    await tap(0);
    await tap(0);

    expect(listApi.addProduct).toHaveBeenCalledTimes(1);
    expect(listApi.addProduct).toHaveBeenCalledWith('milk', null);
    fixture.detectChanges();
    expect(host.querySelectorAll('bk-shelf-card')[0]?.textContent).toContain('On the list');
    expect(host.querySelectorAll('bk-shelf-card')[1]?.textContent).toContain('Add');
    expect(host.querySelectorAll('bk-shelf-card')[1]?.textContent).not.toContain('On the list');
  });

  it('records the second shop on a product picked from its cheaper chip', async () => {
    const {listApi, choose, tap} = await render();
    await choose('Aldi cheaper');

    await tap(0);

    expect(listApi.addProduct).toHaveBeenCalledWith('milk', 'aldi');
  });

  it('shows a product already waiting at any shop as on the list, and a tap there adds nothing', async () => {
    const {listApi, tap, host} = await render([line('x', 'milk', 'aldi')]);

    await tap(0);

    expect(host.querySelectorAll('bk-shelf-card')[0]?.textContent).toContain('On the list');
    expect(listApi.addProduct).not.toHaveBeenCalled();
  });

  it('opens the compare sheet for the product from the button on its tile, without putting it on the list', async () => {
    const {listApi, host, fixture} = await render();
    const drawer = TestBed.inject(CmnDrawerService);
    const open = vi.spyOn(drawer, 'open').mockReturnValue({} as never);

    const buttons = host.querySelectorAll<HTMLButtonElement>(
      'bk-shelf-card button[aria-label^="Compare"]'
    );
    buttons[1]?.click();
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

  it('says the shelf is empty with no products', async () => {
    const {host} = await render([], []);

    expect(host.textContent).toContain('The shelf is empty');
  });

  it('shows an error with a retry when the products do not load', async () => {
    const {host, pricesApi} = await render([], [], false);

    expect(host.textContent).toContain('The shelf did not load');
    expect(pricesApi.all).toHaveBeenCalledTimes(1);
  });
});
