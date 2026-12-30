import {type ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {CmnDrawerService, ToastService} from '@lifekit-hq/ui';
import {of} from 'rxjs';

import {setRegion} from '../../core/region/region';
import {IRELAND} from '../../core/region/region.fixture';
import {HistoryApi} from './history.api';
import type {Trip, TripItem} from './history.model';
import {HistoryPage} from './history.page';
import {ReceiptsApi} from './receipt.api';
import type {ReceiptReaders, ReceiptSheetData} from './receipt.model';
import {ReceiptSheetComponent} from './receipt.sheet';

async function settle(fixture: ComponentFixture<unknown>): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0));
  fixture.detectChanges();
  await Promise.resolve();
  fixture.detectChanges();
}

const ANNA = {id: 'u1', name: 'Anna'};
const NOW = new Date('2026-11-10T09:00:00Z');

function line(id: string, text: string, over: Partial<TripItem> = {}): TripItem {
  return {
    id,
    text,
    checkedAt: '2026-11-05T11:00:00Z',
    checkedBy: ANNA,
    productId: null,
    price: null,
    store: null,
    ...over,
  };
}

const RECEIPT: Trip = {
  id: 't3',
  closedAt: '2026-11-07T12:00:00Z',
  source: 'lidl_plus',
  total: 12.5,
  items: [
    line('i4', 'Butter', {checkedBy: null, price: 2.35, store: null}),
    line('i5', 'Chicken fillets', {checkedBy: null, price: 10.15, store: null}),
  ],
  unavailable: [],
};
const TICKED: Trip = {
  id: 't2',
  closedAt: '2026-11-05T12:00:00Z',
  source: null,
  total: null,
  items: [line('i1', 'Whole milk 2L'), line('i2', 'Bananas', {checkedBy: null})],
  unavailable: [],
};
const OLDER: Trip = {
  id: 't1',
  closedAt: '2026-10-29T12:00:00Z',
  source: null,
  total: null,
  items: [line('i3', 'Rice')],
  unavailable: [],
};
const TRIPS: Trip[] = [RECEIPT, TICKED, OLDER];

const NO_READER: ReceiptReaders = {readers: []};
const MODEL_READER: ReceiptReaders = {readers: [{id: 'model', name: 'Claude Haiku'}]};

async function render(
  trips: Trip[],
  hasMore = false,
  readers: ReceiptReaders = NO_READER,
  saved: Trip | undefined = undefined
) {
  const drawer = {open: vi.fn().mockReturnValue({afterClosed: () => of(saved)})};
  const api = {
    trips: vi.fn().mockResolvedValue({trips, hasMore}),
    reload: vi.fn().mockResolvedValue({added: 1, alreadyOnList: 0}),
  };
  const router = {
    navigateByUrl: vi.fn().mockResolvedValue(true),
    navigate: vi.fn().mockResolvedValue(true),
  };
  TestBed.configureTestingModule({
    providers: [
      {provide: HistoryApi, useValue: api},
      {provide: ReceiptsApi, useValue: {readers: vi.fn().mockResolvedValue(readers)}},
      {provide: CmnDrawerService, useValue: drawer},
      {provide: Router, useValue: router},
      {provide: ToastService, useValue: {error: vi.fn(), success: vi.fn()}},
    ],
  });
  const fixture = TestBed.createComponent(HistoryPage);
  fixture.detectChanges();
  await settle(fixture);
  return {fixture, api, router, drawer, host: fixture.nativeElement as HTMLElement};
}

const flat = (node: Element): string => (node.textContent ?? '').replace(/\s+/g, ' ').trim();

/** The trip rows of the list, not the lines inside an opened trip. */
const tripRows = (host: HTMLElement): HTMLElement[] =>
  Array.from(host.querySelectorAll<HTMLElement>('cmn-list-item-row')).filter(row =>
    /\d (Oct|Nov) /.test(flat(row).slice(0, 14))
  );

/** Opens a trip row; on a PC window the page shows the trip in the pane beside the list. */
async function openTrip(fixture: ComponentFixture<unknown>, row: HTMLElement | undefined) {
  row?.querySelector('button')?.click();
  await settle(fixture);
  return fixture.nativeElement as HTMLElement;
}

describe('HistoryPage', () => {
  const realMatchMedia = window.matchMedia.bind(window);

  beforeEach(() => {
    // A PC window: the list-and-pane page draws its pane from 1280px, below that the trip opens in a sheet.
    window.matchMedia = (query: string): MediaQueryList => ({
      ...realMatchMedia(query),
      matches: query.includes('1280px'),
    });
    // Only the clock: the page's own timers must keep running.
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(NOW);
  });

  afterEach(() => {
    window.matchMedia = realMatchMedia;
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('shows an empty state before the first trip is closed', async () => {
    const {host} = await render([]);

    expect(host.textContent).toContain('No trips yet');
  });

  // BASK-52 concept: the lead is the month's spend at the main shop, from receipts, with how many receipts.
  it('leads with what the month spent at the main shop from receipts, and how many', async () => {
    const second: Trip = {...RECEIPT, id: 't4', closedAt: '2026-11-02T12:00:00Z', total: 7.3};
    const {host} = await render([RECEIPT, second, TICKED, OLDER]);

    const lead = flat(host.querySelector('[data-testid="lead"]') as Element);
    expect(lead).toBe('€19.80 spent at Lidl in November, from 2 receipts');
  });

  it('says so when no receipt has landed this month', async () => {
    const {host} = await render([TICKED, OLDER]);

    expect(flat(host.querySelector('[data-testid="lead"]') as Element)).toBe(
      'No receipts from Lidl yet in November'
    );
  });

  it('draws a row per trip, newest first: day, shop, item count and source, with the total on the right', async () => {
    const {host} = await render(TRIPS);

    expect(tripRows(host).map(flat)).toEqual([
      'Sat 7 Nov Lidl · 2 items · Loyalty receipt €12.50',
      'Thu 5 Nov 2 items · Ticked on the list',
      'Thu 29 Oct 1 item · Ticked on the list',
    ]);
  });

  it('marks a fresh trip ticked on the list as waiting for its receipt once receipts reach this household', async () => {
    const fresh: Trip = {...TICKED, id: 't5', closedAt: '2026-11-09T18:00:00Z'};
    const {host} = await render([fresh, RECEIPT, OLDER]);

    expect(tripRows(host).map(flat)).toEqual([
      'Mon 9 Nov 2 items · Receipt to come',
      'Sat 7 Nov Lidl · 2 items · Loyalty receipt €12.50',
      'Thu 29 Oct 1 item · Ticked on the list',
    ]);
  });

  it('never waits for a receipt in a household that has none', async () => {
    const fresh: Trip = {...TICKED, id: 't5', closedAt: '2026-11-09T18:00:00Z'};
    const {host} = await render([fresh, OLDER]);

    expect(tripRows(host).map(flat)[0]).toBe('Mon 9 Nov 2 items · Ticked on the list');
  });

  it('names only the unavailable count on a trip that bought nothing', async () => {
    const trip: Trip = {
      ...OLDER,
      items: [],
      unavailable: [
        {
          id: 'u1',
          text: 'Oat milk',
          markedAt: '2026-10-29T11:00:00Z',
          markedBy: null,
          store: 'lidl',
        },
      ],
    };
    const {host} = await render([trip]);

    expect(tripRows(host).map(flat)).toEqual(['Thu 29 Oct 1 unavailable · Ticked on the list']);
  });

  it('opens a trip with its lines and prices, then the list lines that were not bought', async () => {
    const trip: Trip = {
      ...RECEIPT,
      unavailable: [
        {
          id: 'u1',
          text: 'Oat milk',
          markedAt: '2026-11-07T11:10:00Z',
          markedBy: ANNA,
          store: 'aldi',
        },
        {id: 'u2', text: 'Хліб', markedAt: '2026-11-07T11:12:00Z', markedBy: null, store: null},
      ],
    };
    const {fixture, host} = await render([trip]);

    const opened = await openTrip(fixture, tripRows(host)[0]);

    const detail = flat(opened.querySelector('[data-testid="trip"]') as Element);
    expect(detail).toContain('Butter €2.35');
    expect(detail).toContain('Chicken fillets €10.15');
    expect(detail.indexOf('On the list, not bought')).toBeGreaterThan(
      detail.indexOf('Chicken fillets')
    );
    expect(detail).toContain('Oat milk Unavailable at Aldi');
    expect(detail).toContain('Хліб Unavailable');
  });

  it('puts an opened trip back on the list and goes to the list', async () => {
    const {fixture, api, router, host} = await render(TRIPS);

    const opened = await openTrip(fixture, tripRows(host)[1]);
    const again = Array.from(opened.querySelectorAll('button')).find(b =>
      b.textContent?.includes('Same as last time')
    );
    again?.click();
    await settle(fixture);

    expect(api.reload).toHaveBeenCalledWith('t2');
    expect(router.navigateByUrl).toHaveBeenCalledWith('/list');
  });

  it('offers older trips only when there are more', async () => {
    const withMore = await render(TRIPS, true);
    expect(withMore.host.textContent).toContain('Show older trips');
    TestBed.resetTestingModule();

    const without = await render(TRIPS, false);
    expect(without.host.textContent).not.toContain('Show older trips');
  });

  const addButtons = (root: ParentNode) =>
    Array.from(root.querySelectorAll('button')).filter(b =>
      b.textContent?.includes('Add to shelf')
    );

  it('offers Add to shelf on a typed item and starts the add flow with its text', async () => {
    const {fixture, router, host} = await render(TRIPS);

    const opened = await openTrip(fixture, tripRows(host)[1]);
    expect(addButtons(opened)).toHaveLength(2);
    addButtons(opened)[0]?.click();
    await settle(fixture);

    expect(router.navigate).toHaveBeenCalledWith(['/prices'], {
      queryParams: {add: 'Whole milk 2L'},
    });
  });

  it('does not offer Add to shelf on an item that came from the shelf', async () => {
    const picked: Trip = {...TICKED, items: [line('x1', 'Butter', {productId: 'p9'})]};
    const {fixture, host} = await render([picked]);

    const opened = await openTrip(fixture, tripRows(host)[0]);

    expect(addButtons(opened)).toHaveLength(0);
  });

  // BASK-91 receipt-prices: Add receipt is for a household whose install has a reader, and only for shops that take receipts.
  describe('Add receipt', () => {
    const addButton = (host: HTMLElement) =>
      host.querySelector<HTMLElement>('[data-testid="add-receipt"] button');

    it('is hidden while the install has no reader', async () => {
      const {host} = await render(TRIPS, false, NO_READER);

      expect(addButton(host)).toBeNull();
    });

    it('opens the receipt sheet with the readers and only the receipt shops the household has on', async () => {
      // Only the shops with the receipts role are offered: Dunnes is on but here has no such role.
      setRegion({
        ...IRELAND,
        shops: IRELAND.shops
          .filter(shop => ['lidl', 'tesco', 'polonez', 'dunnes'].includes(shop.slug))
          .map(shop => (shop.slug === 'dunnes' ? {...shop, roles: ['card']} : shop)),
      });
      const {fixture, host, drawer} = await render(TRIPS, false, MODEL_READER);

      addButton(host)?.click();
      await settle(fixture);

      const [component, config] = drawer.open.mock.calls[0] as [unknown, {data: ReceiptSheetData}];
      expect(component).toBe(ReceiptSheetComponent);
      expect(config.data.readers.map(reader => reader.id)).toEqual(['model']);
      expect(config.data.shops.map(shop => shop.slug)).toEqual(['lidl', 'tesco', 'polonez']);
    });

    it('reads the history again and opens the trip the receipt made', async () => {
      const filed: Trip = {...TICKED, id: 't9', source: 'receipt_photo', total: 8.65};
      const {fixture, host, api} = await render(TRIPS, false, MODEL_READER, filed);
      api.trips.mockResolvedValue({trips: [filed, ...TRIPS], hasMore: false});
      const loads = api.trips.mock.calls.length;

      addButton(host)?.click();
      await settle(fixture);

      expect(api.trips).toHaveBeenCalledTimes(loads + 1);
      expect(flat(host.querySelector('[data-testid="trip"]') as Element)).toContain(
        'Whole milk 2L'
      );
    });

    it('names a trip made from a photo as such, not as a loyalty receipt', async () => {
      const photo: Trip = {...RECEIPT, id: 't8', source: 'receipt_photo'};
      const {host} = await render([photo, TICKED]);

      expect(tripRows(host).map(row => flat(row))[0]).toContain('Receipt photo');
      expect(host.textContent).not.toContain('Receipt to come');
    });
  });
});
