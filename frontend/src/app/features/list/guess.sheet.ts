import {ChangeDetectionStrategy, Component, inject, type OnInit, signal} from '@angular/core';
import {
  AlertComponent,
  ButtonComponent,
  CMN_DRAWER_DATA,
  CmnDrawerRef,
  ListItemRowComponent,
  ListSectionComponent,
  SkeletonComponent,
  TagComponent,
} from '@lifekit-hq/ui';

import {catalogDetail, catalogPrice} from '../catalog/catalog-format';
import {PricesStore} from '../prices/prices.store';
import {ListApi} from './list.api';
import type {Guess, GuessProduct, ListItem} from './list.model';
import {ListStore} from './list.store';
import {ListPhotoComponent} from './list-photo.component';

export interface GuessData {
  readonly item: ListItem;
}

/** The server's own words for a refusal (today's limit reached, Guess not set up), else a generic one. */
function reason(error: unknown): string {
  const message = (error as {error?: {message?: string}} | null)?.error?.message;
  return message ?? 'Guess could not answer. Try again.';
}

/**
 * Bottom sheet: Guess for one typed line. One tap asked the server, which asks its provider to search basket's own catalogue; this
 * shows what came back, the best guess first. A tap on a product links the line, saves its words as another name of the product and,
 * for a catalogue product not yet on the Shelf, puts it there first. "None of these" leaves the line as typed.
 */
@Component({
  selector: 'bk-guess-sheet',
  imports: [
    AlertComponent,
    ButtonComponent,
    ListItemRowComponent,
    ListPhotoComponent,
    ListSectionComponent,
    SkeletonComponent,
    TagComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="flex flex-col gap-cmn-3 px-cmn-6 pt-cmn-4 pb-cmn-6">
      @if (failure(); as message) {
        <cmn-alert [title]="message" variant="error" />
        <cmn-button
          (clicked)="ask()"
          class="block [&_button]:w-full"
          variant="primary"
          size="lg"
          icon="RotateCw"
          >Try again</cmn-button
        >
      } @else if (!answer()) {
        <p class="text-cmn-sm text-text-secondary" role="status">
          Looking for “{{ data.item.text }}” in the shops' catalogue…
        </p>
        <cmn-skeleton shape="section" />
      } @else if (products().length) {
        <cmn-list-section heading="Tap the product you mean" card data-testid="guess-products">
          @for (product of products(); track product.catalog.id; let first = $first) {
            <cmn-list-item-row
              [label]="product.name"
              [sublabel]="describe(product)"
              [action]="!linking()"
              (activated)="pick(product)"
              class="[&_.truncate]:overflow-visible [&_.truncate]:whitespace-normal [&_.truncate]:break-words"
            >
              @if (first && answer()?.best) {
                <cmn-tag meta variant="info">Best guess</cmn-tag>
              }
              <bk-list-photo [name]="product.name" [src]="product.catalog.imageUrl" avatar />
            </cmn-list-item-row>
          }
        </cmn-list-section>
      } @else {
        <p class="text-cmn-sm text-text-secondary" data-testid="guess-none">
          Guess found nothing in the catalogue for “{{ data.item.text }}”.
        </p>
      }
      <cmn-button
        [disabled]="linking()"
        (clicked)="ref.close(false)"
        class="block [&_button]:w-full"
        variant="secondary"
        size="lg"
        >{{ products().length ? 'None of these' : 'Keep as typed' }}</cmn-button
      >
    </div>
  `,
})
export class GuessSheetComponent implements OnInit {
  private readonly api = inject(ListApi);
  private readonly list = inject(ListStore);
  private readonly prices = inject(PricesStore);

  protected readonly data = inject<GuessData>(CMN_DRAWER_DATA);
  protected readonly ref = inject<CmnDrawerRef<boolean>>(CmnDrawerRef);

  protected readonly answer = signal<Guess | null>(null);
  protected readonly failure = signal<string | null>(null);
  protected readonly linking = signal(false);

  protected products(): readonly GuessProduct[] {
    const answer = this.answer();
    return answer ? [...(answer.best ? [answer.best] : []), ...answer.others] : [];
  }

  public ngOnInit(): void {
    void this.ask();
  }

  protected async ask(): Promise<void> {
    this.failure.set(null);
    this.answer.set(null);
    try {
      this.answer.set(await this.api.guess(this.data.item.id));
    } catch (error) {
      this.failure.set(reason(error));
    }
  }

  /** The shop, then what the catalogue says of its size and price. */
  protected describe(product: GuessProduct): string {
    return [
      product.catalog.storeName,
      catalogDetail(product.catalog),
      catalogPrice(product.catalog),
    ]
      .filter(Boolean)
      .join(' · ');
  }

  protected async pick(product: GuessProduct): Promise<void> {
    if (this.linking()) {
      return;
    }
    this.linking.set(true);
    try {
      const productId = product.productId ?? (await this.putOnShelf(product));
      if (productId && (await this.list.linkProduct(this.data.item, productId, true))) {
        void this.prices.load(true);
        this.ref.close(true);
      }
    } finally {
      this.linking.set(false);
    }
  }

  /** The Shelf product a catalogue product becomes: added from its row, then found by the name the server gave it. */
  private async putOnShelf(product: GuessProduct): Promise<string | null> {
    if (!(await this.prices.addFromCatalog(product.catalog))) {
      return null;
    }
    return this.prices.products().find(candidate => candidate.name === product.name)?.id ?? null;
  }
}
