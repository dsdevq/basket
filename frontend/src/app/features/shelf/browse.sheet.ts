import {NgTemplateOutlet} from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  type OnInit,
  signal,
} from '@angular/core';
import {takeUntilDestroyed, toSignal} from '@angular/core/rxjs-interop';
import {FormControl, FormGroup, ReactiveFormsModule} from '@angular/forms';
import {
  ButtonComponent,
  ChipComponent,
  CmnDrawerService,
  InputComponent,
  SkeletonComponent,
} from '@lifekit-hq/ui';

import {activeRegion, shopName} from '../../core/region/region';
import {HabitsStore} from '../habits/habits.store';
import {ListStore} from '../list/list.store';
import {PricesStore} from '../prices/prices.store';
import {BROWSE_PAGE, browseView} from './browse-format';
import {CompareSheetComponent, type CompareSheetData} from './compare.sheet';
import {ShelfCardComponent} from './shelf-card.component';
import type {ShelfTile} from './shelf-format';

const key = (productId: string, store: string | null): string => `${productId}|${store ?? ''}`;

/**
 * Browse: the products the household has, found without typing. One field takes a typed item (Enter adds it as free text) or
 * narrows the products below it by any name they have; under it come Usually bought as photo tiles, what the latest ten trips
 * bought as a sideways row, then All products by aisle as folded sections, a page at a time. The product grid is the pattern
 * of Bring! (a tile per product, tap to add) and the "on your list" state that of the Tesco app. One tap on a tile adds it.
 */
@Component({
  selector: 'bk-browse-sheet',
  imports: [
    ButtonComponent,
    ChipComponent,
    InputComponent,
    NgTemplateOutlet,
    ReactiveFormsModule,
    ShelfCardComponent,
    SkeletonComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="flex flex-col gap-cmn-4 px-cmn-6 pt-cmn-4 pb-cmn-6" data-testid="browse">
      <form [formGroup]="form" (ngSubmit)="addTyped()" class="flex items-center gap-cmn-2">
        <cmn-input
          formControlName="text"
          class="min-w-0 flex-1"
          aria-label="Type an item, or search the products"
          placeholder="Type an item, or search the products"
          enterkeyhint="done"
          autocomplete="off"
        />
        @if (typed().trim()) {
          <cmn-button [loading]="list.adding()" type="submit" variant="primary" icon="Plus"
            >Add</cmn-button
          >
        }
      </form>
      @if (secondName()) {
        <div class="flex flex-wrap gap-cmn-2" role="group" aria-label="Filter">
          <cmn-chip [selected]="cheaperOnly()" (clicked)="cheaperOnly.set(!cheaperOnly())"
            >{{ secondName() }} cheaper</cmn-chip
          >
        </div>
      }
      @if (prices.status() === 'loading') {
        <cmn-skeleton shape="section" />
      } @else if (prices.status() === 'error') {
        <p class="text-cmn-sm text-text-secondary" role="alert">
          The products did not load. Close this and try again.
        </p>
      } @else {
        @if (view().usual.length) {
          <section class="flex flex-col gap-cmn-2" aria-labelledby="browse-usual">
            <h3 id="browse-usual" class="text-cmn-base font-semibold text-text-primary">
              Usually bought
            </h3>
            <div class="grid grid-cols-2 gap-cmn-3 sm:grid-cols-3" data-testid="usual">
              @for (tile of view().usual; track tile.product.id) {
                <ng-container
                  [ngTemplateOutlet]="card"
                  [ngTemplateOutletContext]="{$implicit: tile}"
                />
              }
            </div>
          </section>
        }
        @if (view().recent.length) {
          <section class="flex flex-col gap-cmn-2" aria-labelledby="browse-recent">
            <h3 id="browse-recent" class="text-cmn-base font-semibold text-text-primary">
              Bought in the last 10 trips
            </h3>
            <div class="flex gap-cmn-3 overflow-x-auto pb-cmn-2" data-testid="recent">
              @for (tile of view().recent; track tile.product.id) {
                <div class="w-40 shrink-0">
                  <ng-container
                    [ngTemplateOutlet]="card"
                    [ngTemplateOutletContext]="{$implicit: tile}"
                  />
                </div>
              }
            </div>
          </section>
        }
        <section class="flex flex-col gap-cmn-2" aria-labelledby="browse-all">
          <h3 id="browse-all" class="text-cmn-base font-semibold text-text-primary">
            All products
          </h3>
          @if (!view().sections.length) {
            <p class="text-cmn-sm text-text-secondary" data-testid="browse-empty">
              {{ emptyText() }}
            </p>
          }
          @for (section of view().sections; track section.aisle) {
            <details class="flex flex-col gap-cmn-2" data-testid="aisle" open>
              <summary
                class="flex cursor-pointer items-center justify-between gap-cmn-2 rounded-cmn-md py-cmn-2 text-cmn-sm font-medium text-text-primary"
              >
                <span>{{ section.aisle }}</span>
                <span class="text-text-secondary tabular-nums">{{ section.total }}</span>
              </summary>
              <div class="grid grid-cols-2 gap-cmn-3 pt-cmn-2 sm:grid-cols-3">
                @for (tile of section.tiles; track tile.product.id) {
                  <ng-container
                    [ngTemplateOutlet]="card"
                    [ngTemplateOutletContext]="{$implicit: tile}"
                  />
                }
              </div>
            </details>
          }
          @if (view().shown < view().total) {
            <cmn-button
              (clicked)="limit.set(limit() + page)"
              class="block [&_button]:w-full"
              variant="secondary"
              >Show more ({{ view().total - view().shown }} left)</cmn-button
            >
          }
        </section>
      }
    </div>

    <ng-template #card let-tile>
      <bk-shelf-card
        [tile]="tile"
        [onList]="isOnList(tile)"
        [busy]="pending().has(rowKey(tile))"
        (picked)="pick(tile)"
        (info)="openProduct(tile)"
      />
    </ng-template>
  `,
})
export class BrowseSheetComponent implements OnInit {
  private readonly drawer = inject(CmnDrawerService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly habits = inject(HabitsStore);

  /** The products already open on the list, per shop, so a tile shows it and a second tap does nothing. */
  private readonly onList = computed(
    () =>
      new Set(
        this.list.toBuy().flatMap(item => (item.productId ? [key(item.productId, item.store)] : []))
      )
  );
  private readonly onListAnywhere = computed(
    () => new Set(this.list.toBuy().flatMap(item => (item.productId ? [item.productId] : [])))
  );

  protected readonly prices = inject(PricesStore);
  protected readonly list = inject(ListStore);
  protected readonly page = BROWSE_PAGE;

  protected readonly text = new FormControl('', {nonNullable: true});
  protected readonly form = new FormGroup({text: this.text});
  protected readonly typed = toSignal(this.text.valueChanges, {initialValue: ''});

  protected readonly cheaperOnly = signal(false);
  protected readonly limit = signal(BROWSE_PAGE);
  protected readonly pending = signal<ReadonlySet<string>>(new Set());

  /** The second shop's name for the chip; empty in a region with one shop, which has no cheaper filter. */
  protected readonly secondName = computed(() => {
    const second = activeRegion().secondShop;
    return second ? shopName(second) : '';
  });

  protected readonly view = computed(() =>
    browseView(
      this.prices.products(),
      this.habits.byProduct(),
      this.typed(),
      this.cheaperOnly(),
      this.limit()
    )
  );

  protected readonly emptyText = computed(() =>
    this.typed().trim()
      ? 'Nothing matches. Press Enter to add it to the list as typed.'
      : this.cheaperOnly()
        ? `Nothing is cheaper at ${this.secondName()} today.`
        : 'No products yet. They appear here once they are added on the Prices tab.'
  );

  public ngOnInit(): void {
    if (this.prices.status() !== 'ready') {
      void this.prices.load();
    }
    void this.habits.load();
    void this.list.load(true);
    this.text.valueChanges
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => this.limit.set(BROWSE_PAGE));
  }

  /** The shop an Add records: the second shop while the cheaper chip is on, where that is the point; otherwise none, and the plan chooses. */
  private pickShop(): string | null {
    return this.cheaperOnly() ? activeRegion().secondShop || null : null;
  }

  protected rowKey(tile: ShelfTile): string {
    return key(tile.product.id, this.pickShop());
  }

  /** With the cheaper chip on, a product is on the list when its line at that shop is open; otherwise when it is open anywhere. */
  protected isOnList(tile: ShelfTile): boolean {
    return this.pickShop() === null
      ? this.onListAnywhere().has(tile.product.id)
      : this.onList().has(this.rowKey(tile));
  }

  protected async addTyped(): Promise<void> {
    const value = this.text.value.trim();
    if (value && (await this.list.add(value))) {
      this.text.reset('');
    }
  }

  protected openProduct(tile: ShelfTile): void {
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
