import {activeRegion, culture, shopName} from '../../core/region/region';
import type {Trip} from '../history/history.model';
import type {PlanItem, PlanStorePrice} from '../plan/plan.model';
import {money, shortDate} from '../prices/price-format';
import type {ListItem} from './list.model';

/** Which prices a row shows: the main shop's with the second shop's beside it, only the cheaper one, or none. */
export type ListPrices = 'both' | 'best' | 'none';

/** How rows are grouped: by the main shop's aisle in its walk order, or in the order they were added. */
export type ListGrouping = 'aisle' | 'added';

/** One shop's price on a row. `cheaper` marks the lower of two priced shops. */
export interface PriceCell {
  readonly shop: string;
  readonly name: string;
  readonly text: string;
  readonly cheaper: boolean;
}

export interface ListRow {
  readonly item: ListItem;
  /** The Shelf product's name, shown under the line's own words when it differs; null for a line kept as typed. */
  readonly productName: string | null;
  readonly prices: readonly PriceCell[];
}

export interface ListGroup {
  readonly key: string;
  /** Null for the single group of "as added", which needs no heading. */
  readonly heading: string | null;
  readonly rows: readonly ListRow[];
}

export interface ListLead {
  readonly toBuy: number;
  /** What the main shop's priced lines come to; null when none is priced. */
  readonly mainTotal: number | null;
  readonly priced: number;
  /** How many lines are cheaper at the second shop than at the main one. */
  readonly cheaperAtSecond: number;
  /** The oldest day among the prices counted, for "Prices from …". */
  readonly oldest: string | null;
}

/** The section heading of lines with no product to place. */
export const TYPED_HEADING = 'Kept as typed';

function priced(plan: PlanItem | undefined, shop: string): PlanStorePrice | null {
  const entry = plan?.stores.find(store => store.store === shop);
  return entry && entry.state === 'priced' && entry.offer ? entry : null;
}

/** What a line costs at a shop: one pack's price times how many packs the line asks for. */
function lineTotal(plan: PlanItem, entry: PlanStorePrice): number {
  return (entry.offer?.eachPrice ?? 0) * plan.quantity;
}

/** The price cells of a row for the region's two shops, as the setting asks. */
export function priceCells(plan: PlanItem | undefined, mode: ListPrices): PriceCell[] {
  if (mode === 'none' || !plan) {
    return [];
  }
  const {mainShop, secondShop} = activeRegion();
  const main = priced(plan, mainShop);
  const second = priced(plan, secondShop);
  const mainTotal = main ? lineTotal(plan, main) : null;
  const secondTotal = second ? lineTotal(plan, second) : null;
  const secondCheaper = mainTotal !== null && secondTotal !== null && secondTotal < mainTotal;
  const mainCheaper = mainTotal !== null && secondTotal !== null && mainTotal < secondTotal;
  const cells: PriceCell[] = [];
  if (main && mainTotal !== null) {
    cells.push({
      shop: mainShop,
      name: shopName(mainShop),
      text: money(mainTotal),
      cheaper: mainCheaper,
    });
  }
  if (second && secondTotal !== null) {
    cells.push({
      shop: secondShop,
      name: shopName(secondShop),
      text: money(secondTotal),
      cheaper: secondCheaper,
    });
  }
  if (mode === 'best' && cells.length > 1) {
    return [cells.find(cell => cell.cheaper) ?? cells[0]];
  }
  return cells;
}

/**
 * The open lines as rows, grouped. By aisle: sections in the main shop's walk order (the server ranks them), lines in the order
 * they were added within one, and lines kept as typed last under their own heading. As added: one group, oldest first.
 */
export function listGroups(
  items: readonly ListItem[],
  plans: ReadonlyMap<string, PlanItem>,
  grouping: ListGrouping,
  mode: ListPrices
): ListGroup[] {
  const rows: (ListRow & {section: string | null; rank: number})[] = items.map(item => {
    const plan = plans.get(item.id);
    const name = plan?.productName ?? null;
    return {
      item,
      productName:
        name && name.trim().toLowerCase() !== item.text.trim().toLowerCase() ? name : null,
      prices: priceCells(plan, mode),
      section: plan?.section ?? null,
      rank: plan?.sectionRank ?? 0,
    };
  });
  if (grouping === 'added') {
    return rows.length ? [{key: 'added', heading: null, rows}] : [];
  }
  const sections = new Map<string, {rank: number; rows: ListRow[]}>();
  const typed: ListRow[] = [];
  for (const row of rows) {
    if (row.section === null) {
      typed.push(row);
      continue;
    }
    const group = sections.get(row.section) ?? {rank: row.rank, rows: []};
    group.rows.push(row);
    sections.set(row.section, group);
  }
  const groups: ListGroup[] = [...sections.entries()]
    .sort(([, a], [, b]) => a.rank - b.rank)
    .map(([heading, group]) => ({key: heading, heading, rows: group.rows}));
  if (typed.length) {
    groups.push({key: 'typed', heading: TYPED_HEADING, rows: typed});
  }
  return groups;
}

function oldestOf(current: string | null, day: string | null): string | null {
  return day && (current === null || day < current) ? day : current;
}

/** The lead figures of the page, over the open lines (ticked and unavailable ones are not "to buy"). */
export function listLead(
  items: readonly ListItem[],
  plans: ReadonlyMap<string, PlanItem>
): ListLead {
  const {mainShop, secondShop} = activeRegion();
  let total = 0;
  let count = 0;
  let cheaper = 0;
  let oldest: string | null = null;
  for (const item of items) {
    const plan = plans.get(item.id);
    const main = priced(plan, mainShop);
    if (!plan || !main) {
      continue;
    }
    count += 1;
    total += lineTotal(plan, main);
    oldest = oldestOf(oldest, main.observedOn);
    const second = priced(plan, secondShop);
    if (second && lineTotal(plan, second) < lineTotal(plan, main)) {
      cheaper += 1;
      oldest = oldestOf(oldest, second.observedOn);
    }
  }
  return {
    toBuy: items.length,
    mainTotal: count ? total : null,
    priced: count,
    cheaperAtSecond: cheaper,
    oldest,
  };
}

/** "About €23.40 at Lidl for 10 priced lines", or null when nothing is priced. */
export function totalText(lead: ListLead): string | null {
  if (lead.mainTotal === null) {
    return null;
  }
  const lines = lead.priced === 1 ? '1 priced line' : `${lead.priced} priced lines`;
  return `About ${money(lead.mainTotal)} at ${shopName(activeRegion().mainShop)} for ${lines}`;
}

/** "7 lines are cheaper at Aldi", or null when none is. */
export function cheaperText(lead: ListLead): string | null {
  if (!lead.cheaperAtSecond || !activeRegion().secondShop) {
    return null;
  }
  const second = shopName(activeRegion().secondShop);
  return lead.cheaperAtSecond === 1
    ? `1 line is cheaper at ${second}`
    : `${lead.cheaperAtSecond} lines are cheaper at ${second}`;
}

/** "Prices from 5 Nov": the age of the oldest price counted. */
export function agedText(lead: ListLead): string | null {
  return lead.oldest ? `Prices from ${shortDate(lead.oldest)}` : null;
}

/** The last-trip row: the day it was filed in the region's zone, and how many items and what it came to. Null when there is no trip. */
export function tripRow(trip: Trip | undefined): {label: string; detail: string} | null {
  if (!trip) {
    return null;
  }
  const count = trip.items.length;
  return {
    label: new Date(trip.closedAt).toLocaleDateString(culture(), {
      day: 'numeric',
      month: 'short',
      timeZone: activeRegion().timeZone || undefined,
    }),
    detail: [
      count === 1 ? '1 item' : `${count} items`,
      trip.total === null ? null : money(trip.total),
    ]
      .filter(Boolean)
      .join(' · '),
  };
}
