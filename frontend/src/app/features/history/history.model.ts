import type {Person} from '../list/list.model';
import type {StoreId} from '../prices/prices.model';

export interface TripItem {
  readonly id: string;
  readonly text: string;
  readonly checkedAt: string | null;
  /** Who ticked it; null once that person's account is gone. */
  readonly checkedBy: Person | null;
  /** The Shelf product the line was picked as; null for a typed one-off, which can be promoted to the Shelf. */
  readonly productId: string | null;
  /** What the line came to on the receipt; null for a line ticked on the list, which keeps no prices. */
  readonly price: number | null;
  /** The shop it was bought at, when one was known. */
  readonly store: StoreId | null;
}

/** A line marked unavailable on the trip: not on the shelf at the shop. */
export interface UnavailableItem {
  readonly id: string;
  readonly text: string;
  readonly markedAt: string;
  /** Who marked it; null once that person's account is gone. */
  readonly markedBy: Person | null;
  /** The shop it was not available at; null when none was known. */
  readonly store: StoreId | null;
}

/** A shopping trip closed with "Done shopping". */
export interface Trip {
  readonly id: string;
  readonly closedAt: string;
  /** `lidl_plus` for a trip made from a Lidl Plus receipt, `receipt_photo` for one made from a photo of a till receipt; null for one closed on the list. */
  readonly source: 'lidl_plus' | 'receipt_photo' | null;
  /** What the receipt came to; null for a trip closed on the list, which keeps no prices. */
  readonly total: number | null;
  readonly items: readonly TripItem[];
  /** What was marked unavailable on the trip; a receipt brings none of its own. */
  readonly unavailable: readonly UnavailableItem[];
}

export interface TripPage {
  readonly trips: readonly Trip[];
  readonly hasMore: boolean;
}

export interface ReloadResult {
  readonly added: number;
  readonly alreadyOnList: number;
}
