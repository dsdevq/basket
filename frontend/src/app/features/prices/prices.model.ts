/** A shop's slug, as the region names it (`GET /api/region`). */
export type StoreId = string;

/** `current` is usable today; `upcoming` starts later; `ended` has run out since it was read; `unavailable` has no price. */
export type PriceState = 'current' | 'upcoming' | 'ended' | 'unavailable';

export interface Price {
  readonly observedOn: string;
  readonly state: PriceState;
  readonly price: number | null;
  readonly wasPrice: number | null;
  readonly loyaltyPrice: number | null;
  readonly loyaltyScheme: string | null;
  readonly promoText: string | null;
  readonly validFrom: string | null;
  readonly validUntil: string | null;
  /** The lowest price a card holder pays today, when `current`. */
  readonly best: number | null;
  /** False when the shop listed the product as out of stock on the day it was read. */
  readonly inStock: boolean;
}

export interface Listing {
  readonly url: string;
  readonly title: string | null;
  readonly checkedAt: string | null;
  readonly error: string | null;
  /** The shop's photo of the product (https), once a reader has sent one. */
  readonly imageUrl: string | null;
  /** The shop's category path, outermost first, joined with " > " ("Chilled Food > Milk"); null when the shop gave none. */
  readonly category?: string | null;
  /** True once the shop's sweeps no longer list the catalog product this page is. */
  readonly discontinued?: boolean;
  /** True once a person or basket's crew chose this page as the product's equivalent in the shop (a page only suggested is false). */
  readonly confirmed?: boolean;
  /** True when basket's crew linked this page (so `confirmed` is true too): the row says so and offers Unlink, which keeps it from being linked again. */
  readonly linkedByBasket?: boolean;
  /** The catalog row this page is, once a sweep has listed it: what the product's equivalents in the other shops' catalogs are looked up from. */
  readonly catalogId?: string | null;
}

/**
 * The last price really paid, from Lidl Plus receipts: `known`, `none` (connected, but no receipt has this product) or
 * `not_connected` (the Lidl Plus token has not been pasted yet).
 */
export interface Paid {
  readonly state: 'not_connected' | 'none' | 'known';
  readonly price: number | null;
  readonly paidOn: string | null;
}

export interface ProductStore {
  readonly store: StoreId;
  readonly name: string;
  readonly listing: Listing | null;
  readonly price: Price | null;
  readonly lastPaid: Paid | null;
  /** How many pages the matcher suggests for this shop that nobody has confirmed or rejected yet. */
  readonly candidates?: number;
}

/**
 * Why the matcher suggested a page: the same barcode, the same name and size, the same kind of product and size once each shop's own
 * label is left out, a close name with no size to check, or every word of a receipt name (Aldi only).
 */
export type MatchBasis = 'barcode' | 'name_size' | 'generic' | 'name' | 'receipt';

/** A page in a shop that may be the product's equivalent there, waiting for a person's yes or no. */
export interface Candidate {
  readonly id: string;
  readonly store: StoreId;
  readonly url: string;
  readonly title: string | null;
  readonly barcode: string | null;
  readonly basis: MatchBasis;
  readonly score: number;
}

/** Another name for a product, as the household says it ("Яйця" for Free Range Eggs). */
export interface Alias {
  readonly id: string;
  readonly text: string;
}

/**
 * A pair the server proposes from a Lidl Plus receipt that landed on the day of a tick-off trip: the words typed on the list are
 * probably this product. `trips` is how many such trips had both, `lastSeen` the day of the latest.
 */
export interface AliasProposal {
  readonly text: string;
  readonly productId: string;
  readonly productName: string;
  readonly trips: number;
  readonly lastSeen: string;
}

export interface Product {
  readonly id: string;
  readonly name: string;
  readonly stores: readonly ProductStore[];
  /** The other names the household gave it, oldest first. */
  readonly aliases?: readonly Alias[];
}

export type RunOutcome = 'ok' | 'partial' | 'blocked' | 'failed';

/** One sweep of a shop's whole range: `seen` is what it listed, `live` the products the catalog holds after it. */
export interface SweepRun {
  readonly finishedAt: string;
  readonly outcome: RunOutcome;
  readonly seen: number;
  readonly live: number;
  readonly message: string | null;
}

/**
 * How a shop's catalog is doing. `never`: no sweep is recorded (nothing is guessed). `stale`: no complete sweep within `staleAfterDays`
 * (two days after the last complete sweep). `shrunk`: the latest sweep listed under 90% of the last complete one.
 * `discontinuedOnShelf` counts the shelf's pages the shop no longer lists.
 */
export interface CatalogHealth {
  readonly state: 'never' | 'fresh' | 'stale';
  readonly staleAfterDays: number;
  readonly lastSweep: SweepRun | null;
  readonly lastOkAt: string | null;
  readonly live: number;
  readonly discontinued: number;
  readonly discontinuedOnShelf: number;
  readonly shrunk: {readonly seen: number; readonly previous: number} | null;
}

export interface StoreStatus {
  readonly store: StoreId;
  readonly name: string;
  readonly catalog: CatalogHealth;
  readonly lastRun: {
    readonly finishedAt: string;
    readonly outcome: RunOutcome;
    readonly listings: number;
    readonly read: number;
    readonly message: string | null;
  } | null;
}

export interface PricesResponse {
  readonly products: readonly Product[];
  readonly stores: readonly StoreStatus[];
}
