import {NgOptimizedImage} from '@angular/common';
import {ChangeDetectionStrategy, Component, computed, input, output, signal} from '@angular/core';
import {ButtonComponent, SelectableCardComponent, TagComponent} from '@lifekit-hq/ui';

import {type ShelfPrice, shelfPrices, type ShelfTile, tileNames} from './shelf-format';

/**
 * One product on the Shelf, drawn as a card: photo, the household's first saved name (the shop's name when it has none), the
 * shop's name under a saved one, the main and second shop's prices with the cheaper marked, and Add or On the list. Pressing it
 * puts the product on the list; the card stays pressed while it is there. The scale button in the corner opens the compare
 * sheet. With no photo, or one that does not load, the initial letter stands in.
 */
@Component({
  selector: 'bk-shelf-card',
  imports: [ButtonComponent, NgOptimizedImage, SelectableCardComponent, TagComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {class: 'relative block h-full min-w-0'},
  template: `
    <cmn-selectable-card
      [selected]="onList()"
      [disabled]="busy()"
      (clicked)="picked.emit()"
      class="block h-full"
      orientation="vertical"
    >
      <div leading>
        @if (photo(); as src) {
          <img
            [ngSrc]="src"
            (error)="failed.set(src)"
            class="size-28 rounded-cmn-md bg-surface-raised object-contain"
            alt=""
            width="112"
            height="112"
            referrerpolicy="no-referrer"
          />
        } @else {
          <div
            class="flex size-28 items-center justify-center rounded-cmn-md bg-surface-raised text-cmn-3xl font-semibold text-text-secondary"
            aria-hidden="true"
          >
            {{ initial() }}
          </div>
        }
      </div>
      <span class="line-clamp-2 break-words text-cmn-sm font-medium text-text-primary">{{
        names().title
      }}</span>
      @if (names().shopName; as shop) {
        <span class="line-clamp-1 break-words text-cmn-xs text-text-secondary">{{ shop }}</span>
      }
      <span class="flex flex-wrap justify-center gap-x-cmn-3 gap-y-cmn-1" data-testid="prices">
        @for (p of prices(); track p.shop) {
          <span [class]="priceClass(p)" class="flex flex-col items-center text-cmn-xs">
            <span>{{ p.name }} {{ p.text || 'no price' }}</span>
            @if (p.cheaper) {
              <cmn-tag variant="success">Cheaper</cmn-tag>
            }
          </span>
        }
      </span>
      @if (onList()) {
        <cmn-tag variant="info">On the list</cmn-tag>
      } @else {
        <cmn-tag variant="neutral">Add</cmn-tag>
      }
    </cmn-selectable-card>
    <cmn-button
      [aria-label]="'Compare ' + tile().product.name + ' across the shops'"
      (clicked)="compare.emit()"
      class="absolute top-cmn-1 right-cmn-1"
      variant="ghost"
      icon="Scale"
    />
  `,
})
export class ShelfCardComponent {
  public readonly tile = input.required<ShelfTile>();
  public readonly onList = input(false);
  public readonly busy = input(false);
  public readonly picked = output();
  /** The scale button beside the tile: show the product at all four shops. */
  public readonly compare = output();

  /** The address that failed to load, so a changed address is tried again. */
  protected readonly failed = signal<string | null>(null);

  protected readonly photo = computed(() => {
    const src = this.tile().imageUrl;
    return src && src !== this.failed() ? src : null;
  });
  protected readonly names = computed(() => tileNames(this.tile().product));
  protected readonly initial = computed(
    () => this.names().title.trim().charAt(0).toUpperCase() || '?'
  );
  protected readonly prices = computed<readonly ShelfPrice[]>(() =>
    shelfPrices(this.tile().product)
  );

  protected priceClass(price: ShelfPrice): string {
    return price.cheaper ? 'font-semibold text-text-primary' : 'text-text-secondary';
  }
}
