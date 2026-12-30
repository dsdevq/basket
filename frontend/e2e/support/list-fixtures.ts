import type {Page} from '@playwright/test';

// The shopping list and its trip history as the screen specs' mock API serves them to a signed-in visitor.

export const ITEMS: {
  text: string;
  checked: boolean;
  productId?: string;
  store?: string;
  boughtStore?: string;
  unavailableStore?: string;
}[] = [
  {text: 'Milk', checked: false},
  {text: 'Bread', checked: false},
  {text: 'Apples', checked: false},
  {text: 'Rice', checked: true, boughtStore: 'lidl'},
  {text: 'Whole milk 2L', checked: false, productId: 'p1', store: 'aldi'},
  // Not on the shelf at Lidl this trip: the list sets it aside in its own section.
  {text: 'Oat milk', checked: false, unavailableStore: 'lidl'},
].map((item, i) => ({
  id: `item-${i}`,
  ...item,
  productId: item.productId ?? null,
  store: item.store ?? null,
  boughtStore: item.boughtStore ?? null,
  unavailable: item.unavailableStore !== undefined,
  unavailableStore: item.unavailableStore ?? null,
  quantity: null,
  note: null,
  imageUrl: null,
  addedAt: '2026-11-03T09:00:00Z',
  addedBy: {id: 'u1', name: 'Anna'},
  checkedAt: null,
  checkedBy: null,
}));
export const TRIPS = {
  trips: [
    {
      id: 'trip-2',
      closedAt: '2026-11-05T12:00:00Z',
      items: [
        {text: 'Whole milk 2L', by: 'Anna'},
        {text: 'Sourdough bread', by: 'Anna'},
        {text: 'Bananas', by: 'Ben'},
      ],
      unavailable: [{text: 'Oat milk', store: 'lidl'}],
    },
    {
      id: 'trip-3',
      closedAt: '2026-11-04T18:20:00Z',
      source: 'lidl_plus',
      total: 12.5,
      items: [
        {text: 'Chicken fillets', by: 'Anna', price: 6.99},
        {text: 'Free range eggs 12', by: 'Anna', price: 2.89},
        {text: 'Butter', by: 'Ben', price: 2.62},
      ],
      unavailable: [],
    },
    {
      id: 'trip-1',
      closedAt: '2026-10-29T12:00:00Z',
      items: [{text: 'Rice', by: 'Ben'}],
      unavailable: [],
    },
  ].map(trip => ({
    source: null,
    total: null,
    ...trip,
    source: null,
    total: null,
    unavailable: trip.unavailable.map((item, i) => ({
      id: `${trip.id}-unavailable-${i}`,
      text: item.text,
      markedAt: trip.closedAt,
      markedBy: {id: 'u1', name: 'Anna'},
      store: item.store,
    })),
    items: trip.items.map((item, i) => ({
      id: `${trip.id}-item-${i}`,
      text: item.text,
      checkedAt: trip.closedAt,
      checkedBy: {id: item.by === 'Anna' ? 'u1' : 'u2', name: item.by},
      productId: item.text === 'Whole milk 2L' ? 'p1' : null,
      price: 'price' in item ? item.price : null,
      store: null,
    })),
  })),
  hasMore: false,
};

// The routes behind the List and Settings screens. The household has chosen no pack beyond English, so Ukrainian is off, and all six shops are on.
export async function routeListData(page: Page): Promise<void> {
  await page.route('**/api/list', r => r.fulfill({json: {items: ITEMS}}));
  await page.route('**/api/trips', r => r.fulfill({json: TRIPS}));
  await page.route('**/api/household-settings', r =>
    r.fulfill({
      json: {
        packs: [
          {id: 'en', name: 'English', enabled: true},
          {id: 'uk', name: 'Ukrainian', enabled: false},
        ],
        shops: ['lidl', 'aldi', 'tesco', 'dunnes', 'centra', 'polonez'].map(slug => ({
          slug,
          name: slug.charAt(0).toUpperCase() + slug.slice(1),
          enabled: true,
        })),
      },
    })
  );
}

const priced = (store: string, storeName: string, eachPrice: number) => ({
  store,
  storeName,
  state: 'priced',
  observedOn: '2026-11-04',
  price: eachPrice,
  wasPrice: null,
  promoText: null,
  best: false,
  offer: {
    store,
    storeName,
    kind: 'regular',
    isPromo: false,
    deal: 'Shelf price',
    promoText: null,
    card: null,
    buyQuantity: 1,
    payTotal: eachPrice,
    eachPrice,
    shelfPrice: eachPrice,
    referencePrice: null,
    savingPercent: null,
    packSize: '2 L',
    unit: 'l',
    unitPrice: null,
    referenceUnitPrice: null,
    observedOn: '2026-11-04',
    validUntil: null,
    rank: 1,
    flags: [],
    lowestIn90Days: false,
  },
});

/** The plan behind the List: the one product line, Whole milk 2L in Dairy, dearer at Lidl than at Aldi. */
export const PLAN_FOR_LIST = {
  asOf: '2026-11-05',
  staleAfterDays: 3,
  coverage: null,
  items: [
    {
      id: 'item-4',
      text: 'Whole milk 2L',
      productId: 'p1',
      productName: 'Whole milk 2L',
      pickedStore: 'aldi',
      flag: null,
      bestStore: 'aldi',
      stores: [priced('lidl', 'Lidl', 1.55), priced('aldi', 'Aldi', 1.39)],
      lastPaid: [],
      quantity: 1,
      note: null,
      section: 'Dairy',
      sectionRank: 3,
    },
  ],
};

/** Runs a route's own mocks, then swaps the plan for one that prices the list's lines. */
export async function withListPlan(page: Page, base: (page: Page) => Promise<void>): Promise<void> {
  await base(page);
  await page.route('**/api/plan', r => r.fulfill({json: PLAN_FOR_LIST}));
}

/** Waits for the Browse sheet that /shelf opens on the List to draw its tiles, so a screen is taken with them. */
export async function browseTilesDrawn(page: Page): Promise<void> {
  await page.locator('bk-browse-sheet bk-shelf-card').first().waitFor();
}
