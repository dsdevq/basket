import {setRegion} from '../../core/region/region';
import {IRELAND} from '../../core/region/region.fixture';
import type {PlanItem} from '../plan/plan.model';
import {entry, line, offer} from '../plan/plan-fixtures';
import type {ListItem} from './list.model';
import {agedText, cheaperText, listGroups, listLead, priceCells, totalText} from './list-view';

const ANNA = {id: 'u2', name: 'Anna'};

function listItem(id: string, text: string, over: Partial<ListItem> = {}): ListItem {
  return {
    id,
    text,
    checked: false,
    addedAt: '2026-11-03T10:00:00Z',
    addedBy: ANNA,
    checkedAt: null,
    checkedBy: null,
    productId: null,
    store: null,
    imageUrl: null,
    boughtStore: null,
    quantity: null,
    note: null,
    unavailable: false,
    unavailableStore: null,
    ...over,
  };
}

/** A line priced at both shops of the region: Lidl `lidl` euros a pack, Aldi `aldi`. */
function priced(
  id: string,
  lidl: number,
  aldi: number | null,
  over: Partial<PlanItem> = {}
): PlanItem {
  return line({
    id,
    stores: [
      entry({
        store: 'lidl',
        offer: offer({store: 'lidl', eachPrice: lidl}),
        observedOn: '2026-11-05',
      }),
      ...(aldi === null
        ? []
        : [
            entry({
              store: 'aldi',
              storeName: 'Aldi',
              offer: offer({store: 'aldi', eachPrice: aldi}),
              observedOn: '2026-11-04',
            }),
          ]),
    ],
    ...over,
  });
}

function byId(...plans: PlanItem[]): Map<string, PlanItem> {
  return new Map(plans.map(plan => [plan.id, plan]));
}

describe('list view (BASK-52 concept: list_prices and list_grouping)', () => {
  beforeEach(() => setRegion(IRELAND));

  it('shows both shops with the cheaper one marked, a pack price times the quantity', () => {
    const cells = priceCells(priced('a', 1.5, 1.2, {quantity: 2}), 'both');

    expect(cells.map(cell => [cell.shop, cell.text, cell.cheaper])).toEqual([
      ['lidl', '€3.00', false],
      ['aldi', '€2.40', true],
    ]);
  });

  it('shows only the cheaper shop for "best", and nothing for "none"', () => {
    const plan = priced('a', 1.5, 1.2);

    expect(priceCells(plan, 'best').map(cell => cell.shop)).toEqual(['aldi']);
    expect(priceCells(plan, 'none')).toEqual([]);
  });

  it('marks nothing cheaper when the second shop has no price', () => {
    expect(priceCells(priced('a', 1.5, null), 'both').map(cell => cell.cheaper)).toEqual([false]);
  });

  it('groups by the main shop walk order with lines kept as typed last', () => {
    const items = [
      listItem('1', 'Cola', {productId: 'p1'}),
      listItem('2', 'Яйця'),
      listItem('3', 'Apples', {productId: 'p2'}),
    ];
    const plans = byId(
      priced('1', 1, 1, {section: 'Drinks', sectionRank: 5}),
      priced('3', 1, 1, {section: 'Fruit & veg', sectionRank: 0})
    );

    const groups = listGroups(items, plans, 'aisle', 'both');

    expect(groups.map(group => [group.heading, group.rows.map(row => row.item.text)])).toEqual([
      ['Fruit & veg', ['Apples']],
      ['Drinks', ['Cola']],
      ['Kept as typed', ['Яйця']],
    ]);
  });

  it('keeps the order added in one group when grouping is "added"', () => {
    const items = [listItem('1', 'Cola'), listItem('2', 'Apples')];

    const groups = listGroups(items, new Map(), 'added', 'none');

    expect(groups).toHaveLength(1);
    expect(groups[0].heading).toBeNull();
    expect(groups[0].rows.map(row => row.item.text)).toEqual(['Cola', 'Apples']);
  });

  it('adds the product name only when it differs from the typed words', () => {
    const items = [listItem('1', 'Яйця'), listItem('2', 'Milk')];
    const plans = byId(
      priced('1', 1, 1, {productName: 'Eggs', section: 'Dairy'}),
      priced('2', 1, 1, {productName: 'milk', section: 'Dairy'})
    );

    const rows = listGroups(items, plans, 'aisle', 'none')[0].rows;

    expect(rows.map(row => row.productName)).toEqual(['Eggs', null]);
  });

  it('leads with the main shop total of its priced lines, those cheaper at the second shop and the price age', () => {
    const items = [listItem('1', 'A'), listItem('2', 'B', {quantity: 2}), listItem('3', 'C')];
    const plans = byId(priced('1', 2, 1), priced('2', 1, 3, {quantity: 2}), line({id: '3'}));

    const lead = listLead(items, plans);

    expect(lead).toMatchObject({
      toBuy: 3,
      mainTotal: 4,
      priced: 2,
      cheaperAtSecond: 1,
      oldest: '2026-11-04',
    });
    expect(totalText(lead)).toBe('About €4.00 at Lidl for 2 priced lines');
    expect(cheaperText(lead)).toBe('1 line is cheaper at Aldi');
    expect(agedText(lead)).toBe('Prices from 4 Nov');
  });

  it('says nothing about prices when no line is priced', () => {
    const lead = listLead([listItem('1', 'A')], new Map());

    expect(totalText(lead)).toBeNull();
    expect(cheaperText(lead)).toBeNull();
    expect(agedText(lead)).toBeNull();
  });
});
