import {signal} from '@angular/core';
import {type ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {CmnDialogService, CmnDrawerService, ToastService} from '@lifekit-hq/ui';
import {NEVER, of} from 'rxjs';

import {SessionStore} from '../../core/auth/session.store';
import {HabitsApi} from '../habits/habits.api';
import type {Habit} from '../habits/habits.model';
import {HistoryApi} from '../history/history.api';
import {PlanApi} from '../plan/plan.api';
import type {PlanItem} from '../plan/plan.model';
import {PricesApi} from '../prices/prices.api';
import type {AliasProposal, Product} from '../prices/prices.model';
import {ListApi} from './list.api';
import type {ListItem} from './list.model';
import {ListPage} from './list.page';
import {WakeLockService} from './wake-lock.service';

export const ANNA = {id: 'u2', name: 'Anna'};

/** Lets pending promises finish. `whenStable` would wait for the page's 15-second refresh timer. */
export async function settle(fixture: ComponentFixture<unknown>): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0));
  fixture.detectChanges();
  await Promise.resolve();
  fixture.detectChanges();
}

/** `cmn-async-state` keeps a shown skeleton up for a moment, so wait until the loading notice is gone. */
export async function loaded(fixture: ComponentFixture<unknown>): Promise<void> {
  await vi.waitFor(() => {
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Loading');
  });
}

export function item(id: string, text: string, over: Partial<ListItem> = {}): ListItem {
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

export interface Harness {
  readonly fixture: ComponentFixture<ListPage>;
  readonly api: {
    items: ReturnType<typeof vi.fn>;
    add: ReturnType<typeof vi.fn>;
    setChecked: ReturnType<typeof vi.fn>;
    remove: ReturnType<typeof vi.fn>;
    close: ReturnType<typeof vi.fn>;
    addProduct: ReturnType<typeof vi.fn>;
    markUnavailable: ReturnType<typeof vi.fn>;
    clearUnavailable: ReturnType<typeof vi.fn>;
    linkProduct: ReturnType<typeof vi.fn>;
    rejectSuggestion: ReturnType<typeof vi.fn>;
    read: ReturnType<typeof vi.fn>;
    guessAvailable: ReturnType<typeof vi.fn>;
    setDetails: ReturnType<typeof vi.fn>;
  };
  readonly pricesApi: {rejectAliasProposal: ReturnType<typeof vi.fn>};
  readonly habitsApi: {all: ReturnType<typeof vi.fn>};
  readonly toast: {info: ReturnType<typeof vi.fn>};
  readonly dialog: {confirm: ReturnType<typeof vi.fn>};
  readonly drawer: {open: ReturnType<typeof vi.fn>};
  readonly wakeLock: {hold: ReturnType<typeof vi.fn>; release: ReturnType<typeof vi.fn>};
  readonly host: HTMLElement;
}

export function habit(productId: string, name: string, boughtIn: number, usual = true): Habit {
  return {productId, name, boughtIn, lastBoughtAt: '2026-11-05T12:00:00Z', usual};
}

export async function render(
  items: ListItem[],
  habits: Habit[] = [],
  products: Product[] = [],
  proposals: AliasProposal[] = [],
  guessOn = false,
  planItems: PlanItem[] = []
): Promise<Harness> {
  const api = {
    items: vi.fn().mockResolvedValue(items),
    add: vi.fn(),
    setChecked: vi.fn(),
    remove: vi.fn().mockResolvedValue(undefined),
    close: vi.fn().mockResolvedValue({}),
    addProduct: vi
      .fn()
      .mockImplementation((productId: string) =>
        Promise.resolve(item(`new-${productId}`, productId, {productId}))
      ),
    markUnavailable: vi.fn(),
    clearUnavailable: vi.fn(),
    linkProduct: vi
      .fn()
      .mockImplementation((id: string, productId: string) =>
        Promise.resolve(item(id, 'linked', {productId}))
      ),
    rejectSuggestion: vi.fn().mockResolvedValue(undefined),
    read: vi.fn().mockResolvedValue({text: '', quantity: null, note: null, matches: []}),
    guessAvailable: vi.fn().mockResolvedValue(guessOn),
    setDetails: vi.fn(),
  };
  const pricesApi = {
    all: vi.fn().mockResolvedValue({products, stores: []}),
    aliasProposals: vi.fn().mockResolvedValue({proposals}),
    rejectAliasProposal: vi.fn().mockResolvedValue(undefined),
  };
  const habitsApi = {all: vi.fn().mockResolvedValue(habits)};
  const toast = {error: vi.fn(), info: vi.fn(), success: vi.fn()};
  // The page's own detail drawer opens through this too: a ref that stays open until the page closes it.
  const drawer = {open: vi.fn().mockReturnValue({afterClosed: () => NEVER, close: vi.fn()})};
  const wakeLock = {
    hold: vi.fn().mockResolvedValue(undefined),
    release: vi.fn().mockResolvedValue(undefined),
  };
  const dialog = {confirm: vi.fn().mockReturnValue(of(true))};
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      {provide: WakeLockService, useValue: wakeLock},
      {provide: ListApi, useValue: api},
      {
        provide: PlanApi,
        useValue: {
          get: vi.fn().mockResolvedValue({
            asOf: '2026-11-05',
            staleAfterDays: 3,
            items: planItems,
            coverage: null,
          }),
        },
      },
      {
        provide: HistoryApi,
        useValue: {trips: vi.fn().mockResolvedValue({trips: [], hasMore: false})},
      },
      {provide: HabitsApi, useValue: habitsApi},
      {provide: CmnDrawerService, useValue: drawer},
      {provide: CmnDialogService, useValue: dialog},
      {provide: PricesApi, useValue: pricesApi},
      {provide: ToastService, useValue: toast},
      {
        provide: SessionStore,
        useValue: {user: signal({id: 'u1', displayName: 'Denys', role: 'owner'})},
      },
    ],
  });
  const fixture = TestBed.createComponent(ListPage);
  fixture.detectChanges();
  await settle(fixture);
  await loaded(fixture);
  return {
    fixture,
    api,
    habitsApi,
    pricesApi,
    toast,
    dialog,
    drawer,
    wakeLock,
    host: fixture.nativeElement as HTMLElement,
  };
}

export function product(id: string, name: string, aliases: string[] = []): Product {
  return {
    id,
    name,
    stores: [],
    aliases: aliases.map((text, index) => ({id: `${id}-a${index}`, text})),
  };
}

export async function typeText(h: Harness, value: string): Promise<void> {
  const input = h.host.querySelector<HTMLInputElement>('input[aria-label="Add an item"]');
  if (!input) {
    throw new Error('No add field');
  }
  input.value = value;
  input.dispatchEvent(new Event('input'));
  await settle(h.fixture);
}

export function swipeButton(host: HTMLElement, name: string): HTMLButtonElement {
  const button = host.querySelector<HTMLButtonElement>(`button[aria-label="${name}"]`);
  if (!button) {
    throw new Error(`No swipe action named "${name}"`);
  }
  return button;
}
