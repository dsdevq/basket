import {activeRegion, culture} from '../../core/region/region';
import type {Habit} from '../habits/habits.model';
import type {Product} from '../prices/prices.model';
import {cheaperAtSecond, matchesSearch, type ShelfTile, shelfTiles} from './shelf-format';

/** How many products "All products" shows before "Show more", and how many each tap of it adds. */
export const BROWSE_PAGE = 24;

/** The aisle of a product no linked listing gives a category for; it sorts after every named aisle. */
export const OTHER_AISLE = 'Other';

/** What a shop's category path puts between its parts, as the server writes it. */
const CATEGORY_SEPARATOR = ' > ';

/**
 * The aisle a product is filed under: the outermost part of the category its linked listing carries ("Chilled Food" for
 * "Chilled Food > Milk"). The main shop's listing decides when it has a category, else the first listing that has one.
 */
export function aisleOf(product: Product): string {
  const {mainShop} = activeRegion();
  const ranked = [
    ...product.stores.filter(entry => entry.store === mainShop),
    ...product.stores.filter(entry => entry.store !== mainShop),
  ];
  for (const entry of ranked) {
    const aisle = entry.listing?.category?.split(CATEGORY_SEPARATOR)[0]?.trim();
    if (aisle) {
      return aisle;
    }
  }
  return OTHER_AISLE;
}

/** One folded section of All products: an aisle, how many products it holds, and the tiles of those shown so far. */
export interface BrowseSection {
  readonly aisle: string;
  readonly total: number;
  readonly tiles: readonly ShelfTile[];
}

export interface BrowseView {
  /** Bought on two or more of the latest trips: the photo tiles at the top. */
  readonly usual: readonly ShelfTile[];
  /** Bought on one of the latest trips, and not usual: the sideways row. */
  readonly recent: readonly ShelfTile[];
  /** Aisles A to Z with Other last; products A to Z within each. Only the first `limit` products are shown, in that order. */
  readonly sections: readonly BrowseSection[];
  /** Every product the search and the filter keep, shown or not. */
  readonly total: number;
  readonly shown: number;
}

/**
 * What Browse draws. A typed search narrows the aisles only (the habit rows are the empty search's view); the cheaper filter
 * narrows all three. Products are first kept by both, then ordered, then cut to `limit`, so "Show more" only ever adds.
 */
export function browseView(
  products: readonly Product[],
  habits: ReadonlyMap<string, Habit>,
  query: string,
  cheaperOnly: boolean,
  limit: number
): BrowseView {
  const wanted = (product: Product): boolean => !cheaperOnly || cheaperAtSecond(product);
  const kept = products.filter(wanted);
  const searching = query.trim() !== '';
  const usual = searching
    ? []
    : shelfTiles(
        kept.filter(product => habits.get(product.id)?.usual),
        'all',
        'usual',
        habits
      );
  const recent = searching
    ? []
    : shelfTiles(
        kept.filter(product => {
          const habit = habits.get(product.id);
          return habit?.recent && !habit.usual;
        }),
        'all',
        'most',
        habits
      );

  const collator = new Intl.Collator(culture(), {sensitivity: 'base'});
  const ordered = shelfTiles(
    kept.filter(product => matchesSearch(product, query)),
    'all',
    'all',
    habits
  )
    .map(tile => ({tile, aisle: aisleOf(tile.product)}))
    .sort(
      (a, b) =>
        Number(a.aisle === OTHER_AISLE) - Number(b.aisle === OTHER_AISLE) ||
        collator.compare(a.aisle, b.aisle) ||
        collator.compare(a.tile.product.name, b.tile.product.name)
    );

  const totals = new Map<string, number>();
  for (const {aisle} of ordered) {
    totals.set(aisle, (totals.get(aisle) ?? 0) + 1);
  }
  const visible = ordered.slice(0, limit);
  const sections: BrowseSection[] = [];
  for (const {aisle, tile} of visible) {
    const last = sections.at(-1);
    if (last?.aisle === aisle) {
      (last.tiles as ShelfTile[]).push(tile);
    } else {
      sections.push({aisle, total: totals.get(aisle) ?? 0, tiles: [tile]});
    }
  }
  return {usual, recent, sections, total: ordered.length, shown: visible.length};
}
