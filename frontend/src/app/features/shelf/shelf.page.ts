import {DOCUMENT} from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  type OnInit,
  signal,
} from '@angular/core';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {FormControl, ReactiveFormsModule} from '@angular/forms';
import {
  ChipComponent,
  CmnDrawerService,
  EmptyStateComponent,
  PageComponent,
  SearchInputComponent,
  SkeletonComponent,
} from '@lifekit-hq/ui';
import {fromEvent} from 'rxjs';

import {activeRegion} from '../../core/region/region';
import {HabitsStore} from '../habits/habits.store';
import {ListStore} from '../list/list.store';
import {PricesStore} from '../prices/prices.store';
import {CompareSheetComponent, type CompareSheetData} from './compare.sheet';
import {ShelfCardComponent} from './shelf-card.component';
import {type ShelfChip, shelfChips, shelfChipTiles, type ShelfTile} from './shelf-format';

const key = (productId: string, store: string | null): string => `${productId}|${store ?? ''}`;

/**
 * Search by any name a product has, narrow with a chip, tap the products you need, and they are on the shared list: no typing.
 * The product grid is the pattern of Bring! (a tile per product, tap to add) and the "on your list" state is the favourites list
 * of the Tesco app. "Usually bought" is the frequent-items view of AnyList and OurGroceries, worked out from closed trips. The scale button on a tile opens the compare sheet: the product at
 * each of the four shops with price, day and photo, the per-store price row of price-comparison grocery apps.
 */
@Component({
  selector: 'bk-shelf-page',
  imports: [
    ChipComponent,
    EmptyStateComponent,
    PageComponent,
    ReactiveFormsModule,
    SearchInputComponent,
    ShelfCardComponent,
    SkeletonComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <cmn-page [reload]="pullReload" kind="overview">
      <div class="mb-cmn-4 md:max-w-md">
        <cmn-search-input
          [formControl]="search"
          ariaLabel="Search the shelf"
          placeholder="Search by any name"
        />
      </div>
      <div class="mb-cmn-4 flex flex-wrap gap-cmn-2" role="group" aria-label="Show">
        @for (option of options; track option.value) {
          <cmn-chip [selected]="chip() === option.value" (clicked)="select(option.value)">{{
            option.label
          }}</cmn-chip>
        }
      </div>
      @switch (prices.status()) {
        @case ('loading') {
          <cmn-skeleton shape="section" />
        }
        @case ('error') {
          <cmn-empty-state
            (action)="reload()"
            kind="error"
            message="The shelf did not load"
            subMessage="Check your connection."
            actionLabel="Try again"
          />
        }
        @default {
          @if (!tiles().length) {
            <cmn-empty-state
              [message]="empty().message"
              [subMessage]="empty().detail"
              icon="Store"
            />
          } @else {
            <div
              class="grid grid-cols-2 gap-cmn-3 sm:grid-cols-3 lg:grid-cols-4 xl:grid-cols-5"
              aria-label="Products"
              role="group"
            >
              @for (tile of tiles(); track tile.product.id) {
                <bk-shelf-card
                  [tile]="tile"
                  [onList]="isOnList(tile)"
                  [busy]="pending().has(rowKey(tile))"
                  (picked)="pick(tile)"
                  (compare)="compare(tile)"
                />
              }
            </div>
          }
        }
      }
    </cmn-page>
  `,
})
export class ShelfPage implements OnInit {
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly list = inject(ListStore);
  private readonly drawer = inject(CmnDrawerService);
  private readonly query = signal('');

  /** The products open on the list at any shop (or none): on All, a product waiting anywhere is on the list. */
  private readonly onListAnywhere = computed(
    () => new Set(this.list.toBuy().flatMap(item => (item.productId ? [item.productId] : [])))
  );

  protected readonly prices = inject(PricesStore);
  protected readonly habits = inject(HabitsStore);
  protected readonly search = new FormControl('', {nonNullable: true});

  protected readonly options = shelfChips();
  protected readonly chip = signal<ShelfChip>('all');
  protected readonly pending = signal<ReadonlySet<string>>(new Set());

  protected readonly tiles = computed(() =>
    shelfChipTiles(this.prices.products(), this.chip(), this.query(), this.habits.byProduct())
  );
  /** The products already open on the list, per shop, so a tile shows it and a second tap does nothing. */
  protected readonly onList = computed(
    () =>
      new Set(
        this.list.toBuy().flatMap(item => (item.productId ? [key(item.productId, item.store)] : []))
      )
  );
  protected readonly empty = computed(() => {
    if (this.query().trim()) {
      return {message: 'Nothing matches', detail: 'Try another name, or search All.'};
    }
    if (this.chip() === 'usual') {
      return {
        message: 'Nothing usual yet',
        detail:
          'Products you buy on two or more trips show up here. Tap Done shopping on the list to count a trip.',
      };
    }
    if (this.chip() === 'cheaper') {
      return {
        message: 'Nothing is cheaper at the second shop today',
        detail: 'Products it sells for less than the main shop show up here.',
      };
    }
    return {
      message: 'The shelf is empty',
      detail: 'Products appear here once they are added on the Prices tab.',
    };
  });

  public ngOnInit(): void {
    this.search.valueChanges
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(text => this.query.set(text));
    this.reload();
    fromEvent(this.document, 'visibilitychange')
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => {
        if (this.document.visibilityState === 'visible') {
          this.reload(true);
        }
      });
  }

  protected select(value: ShelfChip): void {
    this.chip.set(value);
  }

  protected reload(quiet = false): void {
    void this.loadAll(quiet);
  }

  /** Pull to refresh on this tab root: the shell's pull gesture calls it and waits for the promise. */
  protected readonly pullReload = (): Promise<void> => this.loadAll();

  private async loadAll(quiet = false): Promise<void> {
    await Promise.all([this.habits.load(), this.prices.load(quiet), this.list.load(quiet)]);
  }

  /** The shop an Add records: the second shop on its "cheaper" chip, where that is the point; otherwise none, and the plan chooses. */
  private pickShop(): string | null {
    return this.chip() === 'cheaper' ? activeRegion().secondShop || null : null;
  }

  protected rowKey(tile: ShelfTile): string {
    return key(tile.product.id, this.pickShop());
  }

  /** On "Cheaper" the product is on the list when its line at that shop is open; elsewhere, when it is open anywhere. */
  protected isOnList(tile: ShelfTile): boolean {
    return this.pickShop() === null
      ? this.onListAnywhere().has(tile.product.id)
      : this.onList().has(this.rowKey(tile));
  }

  /** The compare sheet: the product at all four shops, where a shop can be chosen for its list line. */
  protected compare(tile: ShelfTile): void {
    this.drawer.open<boolean, CompareSheetData>(CompareSheetComponent, {
      title: tile.product.name,
      data: {product: tile.product},
      mode: 'sheet',
    });
  }

  protected async pick(tile: ShelfTile): Promise<void> {
    const row = this.rowKey(tile);
    if (this.isOnList(tile) || this.pending().has(row)) {
      return;
    }
    this.pending.update(set => new Set(set).add(row));
    try {
      await this.list.addProduct(tile.product.id, this.pickShop());
    } finally {
      this.pending.update(set => {
        const next = new Set(set);
        next.delete(row);
        return next;
      });
    }
  }
}
