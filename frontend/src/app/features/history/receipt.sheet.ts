import {ChangeDetectionStrategy, Component, computed, inject, signal} from '@angular/core';
import {FormArray, FormControl, FormGroup, ReactiveFormsModule} from '@angular/forms';
import {
  AlertComponent,
  ButtonComponent,
  CMN_DRAWER_DATA,
  CmnDrawerRef,
  FormFieldComponent,
  InputComponent,
  SegmentedComponent,
  SelectComponent,
  type SelectOption,
} from '@lifekit-hq/ui';

import {statusOf} from '../../core/http-status';
import {activeRegion} from '../../core/region/region';
import {money as formatMoney} from '../prices/price-format';
import type {Trip} from './history.model';
import {regionDay} from './history-format';
import {PhotoShrinker} from './photo-shrinker';
import {ReceiptsApi} from './receipt.api';
import type {ReceiptLine, ReceiptSheetData} from './receipt.model';

type LineGroup = FormGroup<{
  name: FormControl<string>;
  quantity: FormControl<string>;
  price: FormControl<string>;
}>;

/** What statusOf says when the request never got an answer. */
const NO_ANSWER = 0;

/** Said only when basket gave no answer at all (the request never arrived). */
const LOST = 'Could not reach basket. Check your connection and try again.';

function toLine(group: LineGroup): ReceiptLine | null {
  const {name, quantity, price} = group.getRawValue();
  const parsed = {
    name: name.trim(),
    quantity: Number(quantity.replace(',', '.')),
    price: Number(price.replace(',', '.')),
  };
  return parsed.name && parsed.quantity > 0 && parsed.price > 0 ? parsed : null;
}

/** The reason basket gave (its `message`), else the lost-connection text when it gave no answer, else a plain failure. */
function messageOf(error: unknown): string {
  const message = (error as {error?: {message?: unknown}} | null)?.error?.message;
  if (typeof message === 'string' && message) {
    return message;
  }
  return statusOf(error) === NO_ANSWER ? LOST : 'Something went wrong. Try again.';
}

const CENTS = 100;

function plain(value: number): string {
  return String(Math.round(value * CENTS) / CENTS);
}

/**
 * Bottom sheet for Add receipt, in two steps. First a shop that takes receipts and a photo taken or chosen; the read runs only on
 * the tap of Read receipt. Then every line the reader found, each one editable and removable, with the date and the total: nothing is
 * saved until the person taps Save receipt, which files the trip. The photo is sent for the read and never kept.
 */
@Component({
  selector: 'bk-receipt-sheet',
  imports: [
    ReactiveFormsModule,
    AlertComponent,
    ButtonComponent,
    FormFieldComponent,
    InputComponent,
    SegmentedComponent,
    SelectComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="flex flex-col gap-cmn-3 px-cmn-6 pt-cmn-4 pb-cmn-6">
      @if (problem()) {
        <cmn-alert [title]="problem()" variant="error" />
      }
      @if (step() === 'photo') {
        <cmn-form-field label="Shop">
          <cmn-select
            [formControl]="shop"
            [options]="shopOptions"
            aria-label="Shop"
            placeholder="Choose a shop"
          />
        </cmn-form-field>
        @if (data.readers.length > 1) {
          <cmn-segmented
            [options]="readerOptions"
            [value]="reader()"
            (valueChange)="reader.set($event)"
            label="Read with"
          />
        }
        <input
          #camera
          (change)="picked($event)"
          class="hidden"
          type="file"
          accept="image/*"
          capture="environment"
          data-testid="camera-input"
        />
        <input
          #library
          (change)="picked($event)"
          class="hidden"
          type="file"
          accept="image/*"
          data-testid="library-input"
        />
        <div class="flex gap-cmn-2">
          <cmn-button
            (clicked)="camera.click()"
            class="block flex-1 [&_button]:w-full"
            variant="secondary"
            icon="Camera"
            >Take photo</cmn-button
          >
          <cmn-button
            (clicked)="library.click()"
            class="block flex-1 [&_button]:w-full"
            variant="secondary"
            icon="ImagePlus"
            >Choose photo</cmn-button
          >
        </div>
        @if (photo()) {
          <p class="text-cmn-sm text-text-secondary" data-testid="photo-state">
            Photo ready: {{ photo()?.name }}
          </p>
        }
        <cmn-button
          [loading]="busy()"
          [disabled]="!shop.value || !photo()"
          (clicked)="read()"
          class="block [&_button]:w-full"
          variant="primary"
          size="lg"
          icon="Receipt"
          >Read receipt</cmn-button
        >
        <p class="text-cmn-xs text-text-secondary">
          The photo is sent to the reader once and is not kept. You check every line before anything
          is saved.
        </p>
      } @else {
        <p class="text-cmn-sm text-text-secondary">
          Check each line against the receipt. Fix a name or a price, remove a line that is not a
          product, or add one the reader missed.
        </p>
        <div class="flex gap-cmn-2">
          <cmn-form-field [hint]="'Year-month-day'" class="flex-1" label="Date">
            <cmn-input [formControl]="date" placeholder="2026-12-12" inputmode="numeric" />
          </cmn-form-field>
          <cmn-form-field class="flex-1" label="Total">
            <cmn-input [formControl]="total" inputmode="decimal" placeholder="0.00" />
          </cmn-form-field>
        </div>
        <div class="flex flex-col gap-cmn-4" data-testid="lines">
          @for (line of lines.controls; track line; let i = $index) {
            <div [formGroup]="line" class="flex flex-col gap-cmn-2" data-testid="line">
              <div class="flex items-center gap-cmn-2">
                <cmn-input
                  [aria-label]="'Name of line ' + (i + 1)"
                  class="min-w-0 flex-1"
                  formControlName="name"
                  autocomplete="off"
                  placeholder="Name"
                />
                <cmn-button
                  [aria-label]="'Remove ' + (line.controls.name.value || 'line')"
                  (clicked)="remove(i)"
                  variant="ghost"
                  icon="Trash2"
                />
              </div>
              <div class="flex gap-cmn-2">
                <cmn-input
                  [aria-label]="'Quantity of line ' + (i + 1)"
                  class="w-24"
                  formControlName="quantity"
                  inputmode="decimal"
                  placeholder="Qty"
                />
                <div class="flex w-32 items-center gap-cmn-1" data-testid="price-field">
                  <span aria-hidden="true" class="text-text-secondary">{{ currency }}</span>
                  <cmn-input
                    [aria-label]="'Price of line ' + (i + 1)"
                    class="min-w-0 flex-1"
                    formControlName="price"
                    inputmode="decimal"
                    placeholder="Price"
                  />
                </div>
              </div>
            </div>
          }
        </div>
        <cmn-button (clicked)="add()" variant="ghost" icon="Plus">Add a line</cmn-button>
        <p class="text-cmn-sm text-text-secondary" data-testid="sum">{{ sumText() }}</p>
        <cmn-button
          [loading]="busy()"
          (clicked)="save()"
          class="block [&_button]:w-full"
          variant="primary"
          size="lg"
          icon="Receipt"
          >Save receipt</cmn-button
        >
      }
    </div>
  `,
})
export class ReceiptSheetComponent {
  private readonly api = inject(ReceiptsApi);
  private readonly shrinker = inject(PhotoShrinker);
  private readonly changes = signal(0);
  protected readonly currency = activeRegion().currencySymbol;
  protected readonly data = inject<ReceiptSheetData>(CMN_DRAWER_DATA);
  protected readonly ref = inject<CmnDrawerRef<Trip>>(CmnDrawerRef);

  protected readonly shopOptions: readonly SelectOption[] = this.data.shops.map(shop => ({
    value: shop.slug,
    label: shop.name,
  }));
  protected readonly readerOptions = this.data.readers.map(reader => ({
    value: reader.id,
    label: reader.name,
  }));
  protected readonly shop = new FormControl<string | null>(
    this.data.shops.length === 1 ? (this.data.shops[0]?.slug ?? null) : null
  );
  protected readonly reader = signal(this.data.readers[0]?.id ?? '');
  protected readonly step = signal<'photo' | 'check'>('photo');
  protected readonly photo = signal<File | null>(null);
  protected readonly busy = signal(false);
  protected readonly problem = signal('');

  protected readonly date = new FormControl(regionDay(Date.now()), {nonNullable: true});
  protected readonly total = new FormControl('', {nonNullable: true});
  protected readonly lines = new FormArray<LineGroup>([]);

  /** What the checked lines add up to, beside the total typed, so a misread price shows. */
  protected readonly sumText = computed(() => {
    this.changes();
    const sum = this.lines.controls.reduce(
      (total, group) => total + (toLine(group)?.price ?? 0),
      0
    );
    return `Lines add up to ${formatMoney(sum)}.`;
  });

  constructor() {
    this.lines.valueChanges.subscribe(() => {
      this.changes.update(n => n + 1);
    });
  }

  protected picked(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.photo.set(input.files?.[0] ?? null);
    this.problem.set('');
  }

  protected async read(): Promise<void> {
    const file = this.photo();
    const shop = this.shop.value;
    if (!file || !shop || this.busy()) {
      return;
    }
    this.busy.set(true);
    this.problem.set('');
    try {
      const sent = await this.shrinker.shrink(file);
      const found = await this.api.read(shop, this.reader(), sent);
      this.lines.clear();
      for (const line of found.lines) {
        this.addGroup(line.name, String(line.quantity), plain(line.price));
      }
      if (!found.lines.length) {
        this.add();
      }
      this.date.setValue(found.date ?? regionDay(Date.now()));
      this.total.setValue(found.total === null ? '' : plain(found.total));
      this.step.set('check');
    } catch (error) {
      this.problem.set(messageOf(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected add(): void {
    this.addGroup('', '1', '');
  }

  protected remove(index: number): void {
    this.lines.removeAt(index);
  }

  protected async save(): Promise<void> {
    const shop = this.shop.value;
    const lines = this.lines.controls.map(toLine);
    if (!shop || this.busy()) {
      return;
    }
    if (!lines.length || lines.some(line => line === null)) {
      this.problem.set('Every line needs a name, a quantity and a price above zero.');
      return;
    }
    const total = this.total.value.trim();
    if (total && Number.isNaN(Number(total.replace(',', '.')))) {
      this.problem.set('The total is not a number.');
      return;
    }
    this.busy.set(true);
    this.problem.set('');
    try {
      this.ref.close(
        await this.api.save({
          shop,
          date: this.date.value.trim(),
          total: total ? Number(total.replace(',', '.')) : null,
          lines: lines.filter((line): line is ReceiptLine => line !== null),
        })
      );
    } catch (error) {
      this.problem.set(messageOf(error));
    } finally {
      this.busy.set(false);
    }
  }

  private addGroup(name: string, quantity: string, price: string): void {
    this.lines.push(
      new FormGroup({
        name: new FormControl(name, {nonNullable: true}),
        quantity: new FormControl(quantity, {nonNullable: true}),
        price: new FormControl(price, {nonNullable: true}),
      })
    );
  }
}
