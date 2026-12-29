import {type ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {ToastService} from '@lifekit-hq/ui';

import {HistoryApi} from './history.api';
import type {Trip} from './history.model';
import {HistoryPage} from './history.page';

async function settle(fixture: ComponentFixture<unknown>): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0));
  fixture.detectChanges();
  await Promise.resolve();
  fixture.detectChanges();
}

const ANNA = {id: 'u1', name: 'Anna'};
const TRIPS: Trip[] = [
  {
    id: 't2',
    closedAt: '2026-11-05T12:00:00Z',
    source: null,
    total: null,
    items: [
      {
        id: 'i1',
        text: 'Whole milk 2L',
        checkedAt: '2026-11-05T11:00:00Z',
        checkedBy: ANNA,
        productId: null,
      },
      {
        id: 'i2',
        text: 'Bananas',
        checkedAt: '2026-11-05T11:05:00Z',
        checkedBy: null,
        productId: null,
      },
    ],
    unavailable: [],
  },
  {
    id: 't1',
    closedAt: '2026-10-29T12:00:00Z',
    source: null,
    total: null,
    items: [
      {id: 'i3', text: 'Rice', checkedAt: '2026-10-29T11:00:00Z', checkedBy: ANNA, productId: null},
    ],
    unavailable: [],
  },
];

async function render(trips: Trip[], hasMore = false) {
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
      {provide: Router, useValue: router},
      {provide: ToastService, useValue: {error: vi.fn(), success: vi.fn()}},
    ],
  });
  const fixture = TestBed.createComponent(HistoryPage);
  fixture.detectChanges();
  await settle(fixture);
  return {fixture, api, router, host: fixture.nativeElement as HTMLElement};
}

describe('HistoryPage', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('shows an empty state before the first trip is closed', async () => {
    const {host} = await render([]);

    expect(host.textContent).toContain('No trips yet');
  });

  it('lists each trip with its date, items and who ticked them', async () => {
    const {host} = await render(TRIPS);

    const text = host.textContent ?? '';
    expect(text).toContain('Thu 5 Nov 2026 · 2 items');
    expect(text).toContain('Thu 29 Oct 2026 · 1 item');
    expect(text).toContain('Whole milk 2L');
    expect(text).toContain('Ticked by Anna');
    expect(text.indexOf('5 Nov')).toBeLessThan(text.indexOf('29 Oct'));
  });

  // The owner's ask: what was not on the shelf is kept, not lost with a deleted line.
  it('lists what was marked unavailable after what was bought, with the shop it was not at', async () => {
    const trip: Trip = {
      ...TRIPS[0],
      unavailable: [
        {
          id: 'u1',
          text: 'Oat milk',
          markedAt: '2026-11-05T11:10:00Z',
          markedBy: ANNA,
          store: 'aldi',
        },
        {id: 'u2', text: 'Хліб', markedAt: '2026-11-05T11:12:00Z', markedBy: null, store: null},
      ],
    };
    const {host} = await render([trip]);

    const rows = Array.from(host.querySelectorAll('cmn-list-item-row')).map(row =>
      (row.textContent ?? '').replace(/\s+/g, ' ').trim()
    );
    expect(host.textContent).toContain('Thu 5 Nov 2026 · 2 items · 2 unavailable');
    expect(rows.slice(2)).toEqual(['Oat milk Unavailable at Aldi', 'Хліб Unavailable']);
  });

  it('names only the unavailable count on a trip that bought nothing, with nothing to put back', async () => {
    const trip: Trip = {
      ...TRIPS[1],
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

    expect(host.textContent).toContain('Thu 29 Oct 2026 · 1 unavailable');
    expect(host.textContent).not.toContain('0 items');
    expect(host.textContent).not.toContain('Same as last time');
  });

  it('marks a trip made from a Lidl Plus receipt with its total, and leaves the others alone', async () => {
    const receipt: Trip = {
      id: 't3',
      closedAt: '2026-11-07T12:00:00Z',
      source: 'lidl_plus',
      total: 12.5,
      items: [
        {
          id: 'i4',
          text: 'Butter',
          checkedAt: '2026-11-07T12:00:00Z',
          checkedBy: null,
          productId: null,
        },
      ],
      unavailable: [],
    };
    const {host} = await render([receipt, ...TRIPS]);

    const text = host.textContent ?? '';
    expect(text).toContain('Sat 7 Nov 2026 · 1 item · Lidl Plus €12.50');
    expect(text).toContain('Thu 5 Nov 2026 · 2 items');
    expect(text).not.toContain('Thu 5 Nov 2026 · 2 items · Lidl');
    expect(text).not.toContain('Ticked by null');
  });

  it('puts a trip back on the list and goes to the list', async () => {
    const {fixture, api, router, host} = await render(TRIPS);
    const first = Array.from(host.querySelectorAll('button')).find(b =>
      b.textContent?.includes('Same as last time')
    );

    first?.click();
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

  const addButtons = (host: HTMLElement) =>
    Array.from(host.querySelectorAll('button')).filter(b =>
      b.textContent?.includes('Add to shelf')
    );

  it('offers Add to shelf on a typed item and starts the add flow with its text', async () => {
    const {fixture, router, host} = await render(TRIPS);

    expect(addButtons(host)).toHaveLength(3);
    addButtons(host)[0]?.click();
    await settle(fixture);

    expect(router.navigate).toHaveBeenCalledWith(['/prices'], {
      queryParams: {add: 'Whole milk 2L'},
    });
  });

  it('does not offer Add to shelf on an item that came from the shelf', async () => {
    const picked: Trip = {
      ...TRIPS[0],
      items: [{id: 'x1', text: 'Butter', checkedAt: null, checkedBy: null, productId: 'p9'}],
    };
    const {host} = await render([picked]);

    expect(addButtons(host)).toHaveLength(0);
  });
});
