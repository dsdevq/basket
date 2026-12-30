import {DatePipe} from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  type OnInit,
  signal,
} from '@angular/core';
import {Router} from '@angular/router';
import {
  ButtonComponent,
  CmnDrawerService,
  EmptyStateComponent,
  ListItemRowComponent,
  ListSectionComponent,
  PageComponent,
  SkeletonComponent,
} from '@lifekit-hq/ui';
import {firstValueFrom} from 'rxjs';

import {activeRegion, shopName} from '../../core/region/region';
import {money} from '../prices/price-format';
import type {Trip, TripItem, UnavailableItem} from './history.model';
import {HistoryStore} from './history.store';
import {itemCount, monthLead, TRIP_SOURCE_LABEL, tripShop, tripSource} from './history-format';
import {ReceiptsApi} from './receipt.api';
import type {ReceiptReaders, ReceiptSheetData} from './receipt.model';
import {ReceiptSheetComponent} from './receipt.sheet';

/**
 * Past shopping trips, newest first, under a lead of what the month's receipts at the main shop came to. A trip is one row: its
 * day, the shop, how many items and where the lines came from, with the total on the right (a tick on the list keeps no
 * prices). A row opens the trip, in the pane beside the list on a PC and in a bottom sheet on a phone: the lines with their
 * prices, then the list lines that were not bought. "Same as last time" puts a trip's bought items back on the list. A typed
 * one-off offers "Add to shelf", the way Bring! lets a custom item you typed be saved into your own catalogue once you have it. "Add receipt"
 * (shown only when a reader is set up) turns a photo of a till receipt into a trip, after the person has checked its lines.
 */
@Component({
  selector: 'bk-history-page',
  imports: [
    DatePipe,
    ButtonComponent,
    EmptyStateComponent,
    ListItemRowComponent,
    ListSectionComponent,
    PageComponent,
    SkeletonComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <cmn-page
      [(detailOpen)]="detailOpen"
      (selectStep)="step($event)"
      detailLabel="Trip"
      kind="split"
    >
      @if (receiptShops(); as shops) {
        <cmn-button
          (clicked)="addReceipt(shops)"
          class="block [&_button]:w-full"
          variant="secondary"
          icon="Receipt"
          data-testid="add-receipt"
          >Add receipt</cmn-button
        >
      }
      @switch (store.status()) {
        @case ('loading') {
          <cmn-skeleton shape="section" />
        }
        @case ('error') {
          <cmn-empty-state
            (action)="store.load()"
            kind="error"
            message="The history did not load"
            subMessage="Check your connection."
            actionLabel="Try again"
          />
        }
        @default {
          @if (!shownTrips().length) {
            <cmn-empty-state
              icon="History"
              message="No trips yet"
              subMessage="Tick what you bought on the list and tap Done shopping. The trip is kept here."
            />
          } @else {
            <div data-testid="lead">
              @if (lead().amount) {
                <p class="font-headline text-cmn-3xl font-semibold text-text-primary">
                  {{ lead().amount }}
                </p>
              }
              <p class="text-cmn-sm text-text-secondary">{{ lead().text }}</p>
            </div>
            <cmn-list-section heading="Trips" card>
              @for (trip of shownTrips(); track trip.id) {
                <cmn-list-item-row
                  [label]="(trip.closedAt | date: 'EEE d MMM') ?? ''"
                  [sublabel]="subline(trip)"
                  [action]="true"
                  [selected]="detailOpen() && selectedId() === trip.id"
                  (activated)="open(trip)"
                >
                  <span amount class="font-semibold text-text-primary text-cmn-sm">{{
                    total(trip)
                  }}</span>
                </cmn-list-item-row>
              }
            </cmn-list-section>
            @if (store.hasMore()) {
              <cmn-button
                [loading]="store.loadingMore()"
                (clicked)="store.loadMore()"
                class="block [&_button]:w-full"
                variant="secondary"
                >Show older trips</cmn-button
              >
            }
          }
        }
      }

      <div cmnPageDetail>
        @if (selected(); as trip) {
          <div data-testid="trip">
            <h2 class="font-headline text-cmn-xl font-semibold text-text-primary">
              {{ trip.closedAt | date: 'EEEE d MMMM y' }}
            </h2>
            <p class="mb-cmn-4 text-cmn-sm text-text-secondary">{{ subline(trip) }}</p>
            <cmn-list-section heading="Bought" card>
              @for (item of trip.items; track item.id) {
                <cmn-list-item-row
                  [label]="item.text"
                  [sublabel]="item.checkedBy ? 'Ticked by ' + item.checkedBy.name : null"
                  class="[&_.truncate]:overflow-visible [&_.truncate]:whitespace-normal [&_.truncate]:break-words"
                >
                  @if (item.price !== null) {
                    <span amount class="font-semibold text-text-primary text-cmn-sm">{{
                      money(item.price)
                    }}</span>
                  }
                  @if (canPromote(item)) {
                    <cmn-button
                      [aria-label]="'Add ' + item.text + ' to the shelf'"
                      (clicked)="promote(item)"
                      actions
                      variant="ghost"
                      icon="PackagePlus"
                      >Add to shelf</cmn-button
                    >
                  }
                </cmn-list-item-row>
              } @empty {
                <cmn-list-item-row [dimmed]="true" label="Nothing was bought" />
              }
            </cmn-list-section>
            @if (trip.unavailable.length) {
              <cmn-list-section heading="On the list, not bought" card>
                @for (item of trip.unavailable; track item.id) {
                  <cmn-list-item-row
                    [label]="item.text"
                    [sublabel]="unavailableAt(item)"
                    [dimmed]="true"
                    class="[&_.truncate]:overflow-visible [&_.truncate]:whitespace-normal [&_.truncate]:break-words"
                  />
                }
              </cmn-list-section>
            }
            @if (trip.items.length) {
              <cmn-button
                [loading]="store.reloading() === trip.id"
                [disabled]="!!store.reloading()"
                (clicked)="reload(trip)"
                class="block [&_button]:w-full"
                variant="secondary"
                icon="RotateCcw"
                >Same as last time</cmn-button
              >
            }
          </div>
        }
      </div>
      <div cmnPageDetailEmpty class="text-cmn-sm text-text-secondary">
        Choose a trip to see what was bought and what it cost.
      </div>
    </cmn-page>
  `,
})
export class HistoryPage implements OnInit {
  private readonly router = inject(Router);
  private readonly drawer = inject(CmnDrawerService);
  private readonly receipts = inject(ReceiptsApi);
  private readonly readers = signal<ReceiptReaders | null>(null);

  protected readonly store = inject(HistoryStore);
  protected readonly detailOpen = signal(false);
  protected readonly selectedId = signal<string | null>(null);
  /** Trips at a shop the household turned off in My shops stay stored but are not listed. */
  protected readonly shownTrips = computed(() => {
    const chosen = new Set(activeRegion().shops.map(shop => shop.slug));
    return this.store.trips().filter(trip => {
      const shop = tripShop(trip);
      return shop === null || chosen.has(shop);
    });
  });

  protected readonly selected = computed(
    () => this.store.trips().find(trip => trip.id === this.selectedId()) ?? null
  );
  protected readonly lead = computed(() => {
    const main = activeRegion().mainShop;
    return monthLead(this.store.trips(), main ? shopName(main) : '', main, Date.now());
  });
  protected readonly money = money;
  /**
   * What Add receipt offers: nothing (the button is hidden) while no reader is set up, and only the shops the region says take
   * receipts that the household has on (the region lists just those).
   */
  protected readonly receiptShops = computed<ReceiptSheetData | null>(() => {
    const readers = this.readers();
    const shops = activeRegion()
      .shops.filter(shop => shop.roles.includes('receipts'))
      .map(shop => ({slug: shop.slug, name: shop.name}));
    return readers?.readers.length && shops.length ? {readers: readers.readers, shops} : null;
  });

  public ngOnInit(): void {
    void this.store.load().then(() => this.store.loadThroughMonth());
    void this.receipts
      .readers()
      .then(readers => {
        this.readers.set(readers);
      })
      .catch(() => {
        this.readers.set(null);
      });
  }

  /** Opens the receipt sheet; a saved receipt is a trip, so the history is read again and the new trip is opened. */
  protected async addReceipt(data: ReceiptSheetData): Promise<void> {
    const ref = this.drawer.open<Trip>(ReceiptSheetComponent, {
      title: 'Add receipt',
      mode: 'sheet',
      data,
    });
    const saved = await firstValueFrom(ref.afterClosed(), {defaultValue: undefined});
    if (saved) {
      await this.store.load();
      this.open(saved);
    }
  }

  protected open(trip: Trip): void {
    this.selectedId.set(trip.id);
    this.detailOpen.set(true);
  }

  /** ArrowDown and ArrowUp in the list move the chosen trip one row. */
  protected step(direction: 1 | -1): void {
    const trips = this.store.trips();
    const at = trips.findIndex(trip => trip.id === this.selectedId());
    const next = trips[Math.min(trips.length - 1, Math.max(0, at + direction))];
    if (next) {
      this.open(next);
    }
  }

  /** The shop, how many items and where the lines came from; what was not bought is added when something was not. */
  protected subline(trip: Trip): string {
    const shop = tripShop(trip);
    const unavailable = trip.unavailable.length ? [`${trip.unavailable.length} unavailable`] : [];
    const count = trip.items.length || !unavailable.length ? [itemCount(trip)] : [];
    return [
      ...(shop ? [shopName(shop)] : []),
      ...count,
      ...unavailable,
      TRIP_SOURCE_LABEL[tripSource(trip, this.store.trips(), Date.now())],
    ].join(' · ');
  }

  /** What the receipt came to; a trip ticked on the list keeps no prices, so its row has no amount. */
  protected total(trip: Trip): string {
    return trip.total === null ? '' : money(trip.total);
  }

  /** A typed one-off: a line with no product behind it. */
  protected canPromote(item: TripItem): boolean {
    return item.productId === null;
  }

  /** Starts the add-to-shelf flow: the Prices tab's add-a-product box with the typed text in it, ready to confirm. */
  protected promote(item: TripItem): void {
    void this.router.navigate(['/prices'], {queryParams: {add: item.text}});
  }

  /** The shop it was not on the shelf at, when one was known. */
  protected unavailableAt(item: UnavailableItem): string {
    return item.store ? `Unavailable at ${shopName(item.store)}` : 'Unavailable';
  }

  protected async reload(trip: Trip): Promise<void> {
    if (await this.store.reload(trip)) {
      await this.router.navigateByUrl('/list');
    }
  }
}
