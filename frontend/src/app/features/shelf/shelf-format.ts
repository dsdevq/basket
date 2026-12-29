import {activeRegion, culture, shopName} from '../../core/region/region';
import type {Habit} from '../habits/habits.model';
import {money} from '../prices/price-format';
import type {Product, ProductStore, StoreId} from '../prices/prices.model';

/** What the Shelf is showing: every product, or the ones one shop sells. */
export type ShelfFilter = 'all' | StoreId;

/**
 * How the Shelf is ordered and narrowed by what closed trips say: every product as listed, the ones bought most first, or
 * only the ones usually bought.
 */
export type ShelfView = 'all' | 'most' | 'usual';

/** One card: a product, the shop's entry whose reading it shows, and the photo to draw. */
export interface ShelfTile {
  readonly product: Product;
  readonly entry: ProductStore | null;
  readonly imageUrl: string | null;
  /** How many closed trips bought it; 0 when none did. */
  readonly boughtIn: number;
}

/** A shop with no page linked for a product can still be where it was bought: a receipt gives its price and day. */
function boughtThere(entry: ProductStore): boolean {
  return entry.lastPaid?.state === 'known';
}

function cheapest(product: Product): ProductStore | null {
  const read = product.stores.filter(entry => entry.listing && entry.price);
  const current = read.filter(
    entry => entry.price?.state === 'current' && entry.price.best !== null
  );
  const lowest = [...current].sort((a, b) => (a.price?.best ?? 0) - (b.price?.best ?? 0))[0];
  return (
    lowest ??
    read[0] ??
    product.stores.find(entry => entry.listing) ??
    product.stores.find(boughtThere) ??
    null
  );
}

function shopTiles(
  products: readonly Product[],
  filter: ShelfFilter
): Omit<ShelfTile, 'boughtIn'>[] {
  if (filter === 'all') {
    return products.map(product => {
      const entry = cheapest(product);
      const imageUrl =
        entry?.listing?.imageUrl ??
        product.stores.find(candidate => candidate.listing?.imageUrl)?.listing?.imageUrl ??
        null;
      return {product, entry, imageUrl};
    });
  }
  return products.flatMap(product => {
    const entry = product.stores.find(
      candidate => candidate.store === filter && (candidate.listing || boughtThere(candidate))
    );
    return entry ? [{product, entry, imageUrl: entry.listing?.imageUrl ?? null}] : [];
  });
}

/**
 * The cards for a filter. A shop's filter keeps the products that shop has a page for, or that a receipt shows were bought there
 * (the Lidl Plus receipts seed the Lidl shelf), and shows that shop's reading and photo. "All" keeps every product and shows the shop with the lowest current price, or the first with any reading.
 */
export function shelfTiles(
  products: readonly Product[],
  filter: ShelfFilter,
  view: ShelfView = 'all',
  habits: ReadonlyMap<string, Habit> = new Map()
): ShelfTile[] {
  const tiles = shopTiles(products, filter).map(tile => ({
    ...tile,
    boughtIn: habits.get(tile.product.id)?.boughtIn ?? 0,
  }));
  if (view === 'all') {
    return tiles;
  }
  const kept = view === 'usual' ? tiles.filter(tile => habits.get(tile.product.id)?.usual) : tiles;
  // A stable sort: products bought equally often (or never) keep the Shelf's own order.
  return [...kept].sort((a, b) => b.boughtIn - a.boughtIn);
}

/**
 * The Shelf's own filter chips: what the household usually buys, what the second shop sells for less than the main shop, or
 * everything. The shops come from the region, so a region with one shop has no "cheaper" chip.
 */
export type ShelfChip = 'usual' | 'cheaper' | 'all';

export function shelfChips(): readonly {readonly value: ShelfChip; readonly label: string}[] {
  const second = activeRegion().secondShop;
  return [
    {value: 'usual', label: 'Usually bought'},
    ...(second ? [{value: 'cheaper' as const, label: `${shopName(second)} cheaper`}] : []),
    {value: 'all', label: 'All'},
  ];
}

const SHOPS_COMPARED = 2;

/** One shop's price on a tile; `cheaper` marks the lower of two current prices. */
export interface ShelfPrice {
  readonly shop: string;
  readonly name: string;
  /** The best price today, or empty when the shop has none current. */
  readonly text: string;
  readonly amount: number | null;
  readonly cheaper: boolean;
}

function currentBest(product: Product, shop: string): number | null {
  const price = product.stores.find(entry => entry.store === shop)?.price;
  return price?.state === 'current' ? price.best : null;
}

/** The main shop's price and the second shop's, in that order; the cheaper is marked only when both are current and differ. */
export function shelfPrices(product: Product): readonly ShelfPrice[] {
  const {mainShop, secondShop} = activeRegion();
  const shops = [mainShop, secondShop].filter(shop => shop);
  const amounts = shops.map(shop => currentBest(product, shop));
  const both = amounts.length === SHOPS_COMPARED && amounts[0] !== null && amounts[1] !== null;
  const lowest = both ? Math.min(...(amounts as number[])) : null;
  const tied = both && amounts[0] === amounts[1];
  return shops.map((shop, at) => ({
    shop,
    name: shopName(shop),
    text: money(amounts[at] ?? null),
    amount: amounts[at] ?? null,
    cheaper: !tied && lowest !== null && amounts[at] === lowest,
  }));
}

/** Whether the second shop sells it for less than the main shop today. */
export function cheaperAtSecond(product: Product): boolean {
  const {mainShop, secondShop} = activeRegion();
  const main = currentBest(product, mainShop);
  const second = currentBest(product, secondShop);
  return main !== null && second !== null && second < main;
}

/** What a tile calls the product: the household's first saved name, else the shop's; the shop's name goes under a saved one. */
export function tileNames(product: Product): {
  readonly title: string;
  readonly shopName: string | null;
} {
  const saved = product.aliases?.[0]?.text.trim();
  return saved ? {title: saved, shopName: product.name} : {title: product.name, shopName: null};
}

/** Whether a product matches what was typed, by any of its names: the household's own, the Shelf's and each shop's. */
export function matchesSearch(product: Product, query: string): boolean {
  const needle = query.trim().toLocaleLowerCase(culture());
  if (!needle) {
    return true;
  }
  const names = [
    product.name,
    ...(product.aliases ?? []).map(alias => alias.text),
    ...product.stores.flatMap(entry => [entry.name, entry.listing?.title ?? '']),
  ];
  return names.some(name => name.toLocaleLowerCase(culture()).includes(needle));
}

/** The tiles a chip and a search keep. Usually bought comes most-bought first; the others keep the Shelf's own order. */
export function shelfChipTiles(
  products: readonly Product[],
  chip: ShelfChip,
  query: string,
  habits: ReadonlyMap<string, Habit>
): ShelfTile[] {
  const matching = products.filter(product => matchesSearch(product, query));
  if (chip === 'usual') {
    return shelfTiles(matching, 'all', 'usual', habits);
  }
  const tiles = shelfTiles(matching, 'all', 'all', habits);
  return chip === 'cheaper' ? tiles.filter(tile => cheaperAtSecond(tile.product)) : tiles;
}
