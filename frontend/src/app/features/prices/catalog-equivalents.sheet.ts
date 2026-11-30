import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  type OnInit,
  signal,
} from '@angular/core';
import {
  CMN_DRAWER_DATA,
  ListItemRowComponent,
  ListSectionComponent,
  SkeletonComponent,
  TagComponent,
} from '@lifekit-hq/ui';

import {CatalogApi} from '../catalog/catalog.api';
import type {CatalogEquivalentItem, CatalogEquivalents} from '../catalog/catalog.model';
import {catalogDetail, catalogPrice, comparisonLine} from '../catalog/catalog-format';
import {PricesStore} from './prices.store';

export interface CatalogEquivalentsSheetData {
  readonly productName: string;
  readonly catalogId: string;
  /** The shop the starting page is in ("Aldi"). */
  readonly storeName: string;
}

/**
 * One shelf product across the shops' catalogs: starting from its page in one shop, the best matches in each of the other shops with
 * the price per unit beside it. A shop whose catalog holds no products says so (its sweep is stalled or has not run) instead of
 * reading as "no equivalent exists". Read only.
 */
@Component({
  selector: 'bk-catalog-equivalents-sheet',
  imports: [ListItemRowComponent, ListSectionComponent, SkeletonComponent, TagComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div
      class="flex flex-col gap-cmn-3 px-cmn-6 pt-cmn-4 pb-cmn-6"
      data-testid="catalog-equivalents"
    >
      @if (failed()) {
        <p class="m-0 text-cmn-sm text-text-secondary" data-testid="equivalents-error">
          The shop catalogs did not load. Close this and try again.
        </p>
      } @else if (answer(); as found) {
        <cmn-list-section [heading]="'Your page at ' + data.storeName" card>
          <cmn-list-item-row [label]="found.product.item.name" [sublabel]="detail(found.product)">
            <span amount class="text-cmn-sm font-semibold text-text-primary">{{
              price(found.product)
            }}</span>
          </cmn-list-item-row>
        </cmn-list-section>
        @if (found.reason) {
          <p class="m-0 text-cmn-sm text-text-secondary" data-testid="equivalents-no-lookup">
            It states neither a size nor a barcode, so nothing was looked up in the other shops.
          </p>
        } @else {
          @for (shop of found.stores; track shop.store) {
            <cmn-list-section [heading]="shop.storeName" card>
              @for (match of shop.items; track match.item.id) {
                <cmn-list-item-row
                  [label]="match.item.name"
                  [sublabel]="detail(match)"
                  class="[&_.truncate]:overflow-visible [&_.truncate]:whitespace-pre-line [&_.truncate]:break-words"
                >
                  <span amount class="text-cmn-sm font-semibold text-text-primary">{{
                    price(match)
                  }}</span>
                </cmn-list-item-row>
              } @empty {
                <cmn-list-item-row [label]="emptyWords(shop.store)" [dimmed]="true">
                  @if (!catalogLive(shop.store)) {
                    <cmn-tag variant="warning" meta>No catalog</cmn-tag>
                  }
                </cmn-list-item-row>
              }
            </cmn-list-section>
          }
        }
      } @else {
        <cmn-skeleton shape="section" />
      }
    </div>
  `,
})
export class CatalogEquivalentsSheetComponent implements OnInit {
  private readonly api = inject(CatalogApi);
  private readonly prices = inject(PricesStore);
  private readonly live = computed(
    () => new Map(this.prices.stores().map(status => [status.store, status.catalog.live]))
  );
  protected readonly data = inject<CatalogEquivalentsSheetData>(CMN_DRAWER_DATA);

  protected readonly answer = signal<CatalogEquivalents | null>(null);
  protected readonly failed = signal(false);

  public ngOnInit(): void {
    this.api
      .equivalents(this.data.catalogId)
      .then(answer => this.answer.set(answer))
      .catch(() => this.failed.set(true));
  }

  protected price(match: CatalogEquivalentItem): string {
    return catalogPrice(match.item);
  }

  /** The shop's own facts, then basket's comparison per unit on its own line. */
  protected detail(match: CatalogEquivalentItem): string {
    return [catalogDetail(match.item), comparisonLine(match.comparison)].filter(Boolean).join('\n');
  }

  protected catalogLive(store: string): boolean {
    return (this.live().get(store as never) ?? 0) > 0;
  }

  protected emptyWords(store: string): string {
    return this.catalogLive(store)
      ? 'Nothing in this catalog matches yet'
      : 'Its catalog has no products yet, so nothing can match';
  }
}
