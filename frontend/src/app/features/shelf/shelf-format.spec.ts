import {setRegion} from '../../core/region/region';
import {IRELAND} from '../../core/region/region.fixture';
import type {Habit} from '../habits/habits.model';
import type {Price, Product, ProductStore, StoreId} from '../prices/prices.model';
import {
  cheaperAtSecond,
  matchesSearch,
  shelfChips,
  shelfChipTiles,
  shelfPrices,
  shelfTiles,
  tileNames,
} from './shelf-format';

function price(over: Partial<Price> = {}): Price {
  return {
    observedOn: '2026-11-05',
    state: 'current',
    price: 2.15,
    wasPrice: null,
    loyaltyPrice: null,
    loyaltyScheme: null,
    promoText: null,
    validFrom: null,
    validUntil: null,
    best: 2.15,
    inStock: true,
    ...over,
  };
}

function entry(
  store: StoreId,
  listing: {imageUrl?: string; price?: Price} | null,
  name = store[0]?.toUpperCase() + store.slice(1)
): ProductStore {
  return {
    store,
    name,
    listing: listing && {
      url: `https://example.test/${store}`,
      title: null,
      checkedAt: null,
      error: null,
      imageUrl: listing.imageUrl ?? null,
    },
    price: listing?.price ?? null,
    lastPaid: null,
  };
}

function product(id: string, stores: ProductStore[]): Product {
  const all: StoreId[] = ['lidl', 'aldi'];
  return {
    id,
    name: `Product ${id}`,
    stores: all.map(shop => stores.find(s => s.store === shop) ?? entry(shop, null)),
  };
}

describe('shelf tiles', () => {
  const milk = product('milk', [
    entry('lidl', {price: price({best: 1.29, price: 1.29}), imageUrl: 'https://img.test/lidl.jpg'}),
    entry('aldi', {price: price({best: 1.89}), imageUrl: 'https://img.test/aldi.jpg'}),
  ]);
  const bread = product('bread', [entry('aldi', {price: price({best: 1.85})})]);
  const eggs = product('eggs', [entry('lidl', {})]);
  const nothing = product('nothing', []);
  const all = [milk, bread, eggs, nothing];

  it('keeps every product on All and shows the shop with the lowest current price', () => {
    const tiles = shelfTiles(all, 'all');

    expect(tiles.map(tile => tile.product.id)).toEqual(['milk', 'bread', 'eggs', 'nothing']);
    expect(tiles[0]?.entry?.store).toBe('lidl');
    expect(tiles[0]?.imageUrl).toBe('https://img.test/lidl.jpg');
    expect(tiles[2]?.entry?.store).toBe('lidl');
    expect(tiles[3]?.entry).toBeNull();
  });
});

// BASK-52 concept: chips Usually bought, <second shop> cheaper, All; the shops come from the region.
describe('shelf chips', () => {
  const milk = product('milk', [
    entry('lidl', {price: price({best: 1.29})}),
    entry('aldi', {price: price({best: 1.19})}),
  ]);
  const bread = product('bread', [
    entry('lidl', {price: price({best: 1.0})}),
    entry('aldi', {price: price({best: 1.85})}),
  ]);
  const eggs = product('eggs', [entry('lidl', {price: price({best: 2.5})})]);
  const habit = (productId: string, boughtIn: number, usual: boolean): Habit => ({
    productId,
    name: productId,
    boughtIn,
    lastBoughtAt: '2026-11-05T12:00:00Z',
    usual,
  });
  const habits = new Map([
    ['bread', habit('bread', 3, true)],
    ['eggs', habit('eggs', 5, true)],
    ['milk', habit('milk', 1, false)],
  ]);

  it("offers Usually bought, the second shop's cheaper and All, named from the region", () => {
    expect(shelfChips()).toEqual([
      {value: 'usual', label: 'Usually bought'},
      {value: 'cheaper', label: 'Aldi cheaper'},
      {value: 'all', label: 'All'},
    ]);
  });

  it('has no cheaper chip in a region with one shop', () => {
    setRegion({...IRELAND, secondShop: '', shops: IRELAND.shops.slice(0, 1)});

    expect(shelfChips().map(chip => chip.value)).toEqual(['usual', 'all']);
  });

  it('shows the main and the second shop price, and marks only the lower one', () => {
    expect(shelfPrices(milk)).toEqual([
      {shop: 'lidl', name: 'Lidl', text: '€1.29', amount: 1.29, cheaper: false},
      {shop: 'aldi', name: 'Aldi', text: '€1.19', amount: 1.19, cheaper: true},
    ]);
  });

  it('marks nothing when a price is missing or the two are equal', () => {
    const tie = product('tie', [
      entry('lidl', {price: price({best: 1.5})}),
      entry('aldi', {price: price({best: 1.5})}),
    ]);

    expect(shelfPrices(eggs).map(p => p.cheaper)).toEqual([false, false]);
    expect(shelfPrices(eggs)[1]?.text).toBe('');
    expect(shelfPrices(tie).map(p => p.cheaper)).toEqual([false, false]);
  });

  it('counts a product cheaper at the second shop only when both prices are current and it is lower', () => {
    expect(cheaperAtSecond(milk)).toBe(true);
    expect(cheaperAtSecond(bread)).toBe(false);
    expect(cheaperAtSecond(eggs)).toBe(false);
  });

  it('keeps the usually bought, most bought first, and the cheaper ones in Shelf order', () => {
    const products = [milk, bread, eggs];

    expect(shelfChipTiles(products, 'usual', '', habits).map(t => t.product.id)).toEqual([
      'eggs',
      'bread',
    ]);
    expect(shelfChipTiles(products, 'cheaper', '', habits).map(t => t.product.id)).toEqual([
      'milk',
    ]);
    expect(shelfChipTiles(products, 'all', '', habits).map(t => t.product.id)).toEqual([
      'milk',
      'bread',
      'eggs',
    ]);
  });
});

// BASK-52 concept: search by any name, the household's own and the shop's.
describe('shelf search and names', () => {
  const lidlEggs = entry('lidl', {});
  const eggs: Product = {
    id: 'eggs',
    name: 'Free Range Eggs',
    stores: [
      {
        ...lidlEggs,
        listing: lidlEggs.listing && {...lidlEggs.listing, title: 'Birchwood Free Range Eggs'},
      },
    ],
    aliases: [
      {id: 'a1', text: 'Яйця'},
      {id: 'a2', text: 'eggs for baking'},
    ],
  };

  it("names a tile by the household's first saved name and keeps the shop's name under it", () => {
    expect(tileNames(eggs)).toEqual({title: 'Яйця', shopName: 'Free Range Eggs'});
  });

  it("uses the shop's name alone when the household saved none", () => {
    expect(tileNames({...eggs, aliases: []})).toEqual({title: 'Free Range Eggs', shopName: null});
    expect(tileNames({...eggs, aliases: undefined})).toEqual({
      title: 'Free Range Eggs',
      shopName: null,
    });
  });

  it.each([
    ['яйц', 'a saved name, in another script'],
    ['BAKING', 'a second saved name, whatever its case'],
    ['range eggs', "the Shelf's name"],
    ['birchwood', "a shop's own title"],
    ['', 'nothing typed'],
  ])('finds the product by %s (%s)', query => {
    expect(matchesSearch(eggs, query)).toBe(true);
  });

  it('does not find a product by a word none of its names has', () => {
    expect(matchesSearch(eggs, 'butter')).toBe(false);
  });
});
