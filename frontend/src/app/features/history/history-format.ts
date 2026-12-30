import {activeRegion, culture} from '../../core/region/region';
import {money} from '../prices/price-format';
import type {Trip} from './history.model';

/** Where a trip's lines came from: the shop's loyalty receipt, a photo of a till receipt, a tick on the list, or a tick whose receipt has not landed yet. */
export type TripSource = 'receipt' | 'photo' | 'ticked' | 'receipt-due';

export const TRIP_SOURCE_LABEL: Readonly<Record<TripSource, string>> = {
  receipt: 'Loyalty receipt',
  photo: 'Receipt photo',
  ticked: 'Ticked on the list',
  'receipt-due': 'Receipt to come',
};

/** A loyalty receipt is read nightly, so a ticked trip this young may still get one. */
const MS_PER_DAY = 86_400_000;
const RECEIPT_WINDOW_DAYS = 2;
const RECEIPT_WINDOW_MS = RECEIPT_WINDOW_DAYS * MS_PER_DAY;

/** The calendar day of an instant in the region's time zone, as `YYYY-MM-DD`. */
export function regionDay(iso: string | number | Date): string {
  return new Intl.DateTimeFormat('en-CA', {
    timeZone: activeRegion().timeZone,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).format(new Date(iso));
}

const MONTH_KEY_LENGTH = 7;
const CENTS_PER_UNIT = 100;

/** `YYYY-MM` of an instant in the region's time zone. */
export function regionMonth(iso: string | number | Date): string {
  return regionDay(iso).slice(0, MONTH_KEY_LENGTH);
}

/**
 * Whether the household's loyalty receipts reach this history at all: a ticked trip only waits for a receipt when at least one
 * trip has already had one, so a household with no loyalty card never sees "Receipt to come". A photo of a receipt is added by hand
 * and says nothing about the nightly pull.
 */
export function tripSource(trip: Trip, trips: readonly Trip[], now: number): TripSource {
  if (trip.source === 'receipt_photo') {
    return 'photo';
  }
  if (trip.source) {
    return 'receipt';
  }
  const young = now - new Date(trip.closedAt).getTime() < RECEIPT_WINDOW_MS;
  return young && trips.some(other => other.source === 'lidl_plus') ? 'receipt-due' : 'ticked';
}

/** The shop a trip was at: the one most of its lines were bought at, else the shop whose loyalty scheme filed the receipt. */
export function tripShop(trip: Trip): string | null {
  const counts = new Map<string, number>();
  for (const item of trip.items) {
    if (item.store) {
      counts.set(item.store, (counts.get(item.store) ?? 0) + 1);
    }
  }
  const top = [...counts.entries()].sort((a, b) => b[1] - a[1])[0]?.[0];
  if (top) {
    return top;
  }
  if (!trip.source) {
    return null;
  }
  const scheme = trip.source.replaceAll('_', ' ').toLowerCase();
  return (
    activeRegion().shops.find(shop => shop.loyaltyScheme.toLowerCase() === scheme)?.slug ?? null
  );
}

export interface MonthLead {
  /** The money, or an empty string when no receipt has landed this month. */
  readonly amount: string;
  readonly text: string;
  readonly receipts: number;
}

/**
 * The lead of the page: what this month's receipts at the main shop came to. Only receipts count, because a tick on the list
 * keeps no prices.
 */
export function monthLead(
  trips: readonly Trip[],
  shopLabel: string,
  mainShop: string,
  now: number
): MonthLead {
  const month = regionMonth(now);
  const name = new Intl.DateTimeFormat(culture(), {
    month: 'long',
    timeZone: activeRegion().timeZone,
  }).format(now);
  const receipts = trips.filter(
    trip =>
      trip.source !== null &&
      trip.total !== null &&
      regionMonth(trip.closedAt) === month &&
      tripShop(trip) === mainShop
  );
  if (!receipts.length) {
    return {amount: '', text: `No receipts from ${shopLabel} yet in ${name}`, receipts: 0};
  }
  const sum = receipts.reduce((total, trip) => total + (trip.total ?? 0), 0);
  const count = receipts.length === 1 ? '1 receipt' : `${receipts.length} receipts`;
  return {
    amount: money(Math.round(sum * CENTS_PER_UNIT) / CENTS_PER_UNIT),
    text: `spent at ${shopLabel} in ${name}, from ${count}`,
    receipts: receipts.length,
  };
}

/** "3 items", "1 item"; what was not bought is counted apart. */
export function itemCount(trip: Trip): string {
  return trip.items.length === 1 ? '1 item' : `${trip.items.length} items`;
}
