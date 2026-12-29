import type {StoreId} from '../prices/prices.model';
import type {PromoOffer} from '../promotions/promotions.model';
import type {ByShopGroup} from './by-shop.model';

/** Why a line has no best shop; absent when it has one. */
export type PlanFlag = 'unmatched' | 'no_price' | 'stale' | 'out_of_stock' | 'not_comparable';

/** What one shop can say about a line. Only `priced` counts towards covering the list. */
export type PlanStoreState =
  'priced' | 'stale' | 'out_of_stock' | 'not_read' | 'no_price' | 'upcoming' | 'ended';

/** Why a line keeps one shop from covering the list: the line's flag, else that shop's own state, else it has no page there. */
export type PlanBlockReason = PlanFlag | Exclude<PlanStoreState, 'priced'> | 'not_linked';

/** One linked shop for one line: the reading itself (`price`, `wasPrice`, `promoText`) and the normalised `offer`. */
export interface PlanStorePrice {
  readonly store: StoreId;
  readonly storeName: string;
  readonly state: PlanStoreState;
  readonly observedOn: string | null;
  readonly price: number | null;
  readonly wasPrice: number | null;
  readonly promoText: string | null;
  readonly offer: PromoOffer | null;
  readonly best: boolean;
  /** `last_paid` when the price is what was last paid at Lidl, standing in for a reading Lidl has not got; `observedOn` is then the day it was paid. */
  readonly basis?: 'reading' | 'last_paid';
}

/** A price really paid at a shop, from a receipt, with the day. Where Lidl has no fresh reading, one paid in the last 28 days is Lidl's price (`basis` `last_paid`). A weighed product's is the price of a kilo. */
export interface PlanPaid {
  readonly store: StoreId;
  readonly storeName: string;
  readonly price: number;
  readonly paidOn: string;
}

/** One open line of the list. */
export interface PlanItem {
  readonly id: string;
  readonly text: string;
  readonly productId: string | null;
  readonly productName: string | null;
  /** The shop the line was picked at on the Shelf; it does not steer the answer. */
  readonly pickedStore: StoreId | null;
  readonly flag: PlanFlag | null;
  readonly bestStore: StoreId | null;
  readonly stores: readonly PlanStorePrice[];
  /** The latest receipt price at each shop the product was bought at, whether or not that shop's page is linked. */
  readonly lastPaid: readonly PlanPaid[];
  /** How many packs the line asks for (1 when none was set). The prices on the line are one pack's. */
  readonly quantity: number;
  /** The line's note; null when there is none. */
  readonly note: string | null;
  /** Where the region's main shop keeps the line (one of its walk-order sections); null for a line kept as typed. */
  readonly section: string | null;
  /** The section's place in the main shop's walk, 0 first. */
  readonly sectionRank: number;
}

export interface PlanBlocker {
  readonly itemId: string;
  readonly text: string;
  readonly reason: PlanBlockReason;
}

/**
 * The cheapest two shops that together price every open line, when no one shop does. Each line is bought at the shop with the
 * lower unit price (one pack, a card price or a multi-buy counted); `groups` are the shops with their lines, dated prices and subtotals,
 * the shape of the By shop split.
 */
export interface PlanPairSplit {
  readonly total: number;
  /** The day of the oldest price in the total. */
  readonly oldestSeenOn: string | null;
  readonly groups: readonly ByShopGroup[];
}

export interface PlanCoverage {
  /** True when at least one shop prices every open line. */
  readonly singleStore: boolean;
  /** The one that is best for the most lines, when `singleStore`. */
  readonly store: StoreId | null;
  readonly coveredBy: readonly StoreId[];
  /** When not `singleStore`: the shop pricing the most lines (null when none prices any). */
  readonly closestStore: StoreId | null;
  readonly blockers: readonly PlanBlocker[];
  /** When not `singleStore`: the cheapest two shops that together price every line; null when no two shops can. */
  readonly split: PlanPairSplit | null;
}

export interface PlanResponse {
  readonly asOf: string;
  readonly staleAfterDays: number;
  readonly items: readonly PlanItem[];
  readonly coverage: PlanCoverage;
}
