import type {CatalogItem} from '../catalog/catalog.model';
import type {StoreId} from '../prices/prices.model';

export interface Person {
  readonly id: string;
  readonly name: string;
}

export interface ListItem {
  readonly id: string;
  readonly text: string;
  readonly checked: boolean;
  readonly addedAt: string;
  readonly addedBy: Person;
  readonly checkedAt: string | null;
  readonly checkedBy: Person | null;
  /** The product this line was picked as on the Shelf; null for a free-text line. */
  readonly productId: string | null;
  /** The shop it was picked from; null for a free-text line or a pick from "All". */
  readonly store: StoreId | null;
  /** The product's photo address from its shop page; null for a free-text line or a product with no photo. */
  readonly imageUrl: string | null;
  /**
   * Where a ticked line was bought, as recorded in the open trip: the shop it was picked from, else the one the plan suggested,
   * until the person changes it. Null while the line is not ticked, or when no shop was known.
   */
  readonly boughtStore: StoreId | null;
  /** How many packs to buy (2 to 99); null is one. The Plan multiplies its totals by it. */
  readonly quantity: number | null;
  /** A free-text note on the line ("the green ones"); null when there is none. */
  readonly note: string | null;
  /**
   * Marked unavailable on this trip (not on the shelf at the shop): still on the list, set aside from what is to buy until Done
   * shopping files the mark into History. Never true for a ticked line.
   */
  readonly unavailable: boolean;
  /** The shop it was not available at: the pick, else the plan's shop, until the person changes it. Null when none was known. */
  readonly unavailableStore: StoreId | null;
  /** The product this typed line probably is, which the List asks "Is this …?" about; null once linked, turned down or when none fits. */
  readonly suggestion?: Suggestion | null;
}

export interface Suggestion {
  readonly productId: string;
  readonly name: string;
  /** The words the matcher read, without an amount or count: the ones Yes saves as a name and No turns down. */
  readonly words: string;
}

/** What basket reads in typed words: the item's words, a count as the quantity, an amount (and leftover words) as the note, and the Shelf products that fit. */
export interface Reading {
  readonly text: string;
  readonly quantity: number | null;
  readonly note: string | null;
  readonly matches: readonly {
    readonly productId: string;
    readonly name: string;
    readonly kind: 'known' | 'likely' | 'possible';
  }[];
}

/** The most packs of one line, as the server accepts. */
export const MAX_QUANTITY = 99;

/** The longest note, as the server accepts. */
export const MAX_NOTE_LENGTH = 200;

/** A product Guess offers. `productId` is the Shelf product it already is; null means picking it puts it on the Shelf first. */
export interface GuessProduct {
  /** The name the product has on the Shelf. */
  readonly name: string;
  readonly productId: string | null;
  readonly catalog: CatalogItem;
}

/** What Guess answered for a line: the one it is sure of, up to two others, or none at all. `cached` answers cost nothing. */
export interface Guess {
  readonly best: GuessProduct | null;
  readonly others: readonly GuessProduct[];
  readonly cached: boolean;
}
