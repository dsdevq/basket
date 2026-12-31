import {
  booleanAttribute,
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  output,
} from '@angular/core';
import {ButtonComponent, CheckboxComponent, IconComponent} from '@lifekit-hq/ui';

import {ListPhotoComponent} from './list-photo.component';
import type {ListRow} from './list-view';

/**
 * One line of the list: a tick, the product photo with the adder's initial, the line's own words with its quantity, the
 * product name and note under them, and the shop prices. 60 px tall on a phone, 52 px from the medium width up; in shop mode
 * 64 px, and one tap on the row ticks it. Outside shop mode the tick is its own control and the row opens the line.
 */
@Component({
  selector: 'bk-list-line',
  imports: [ButtonComponent, CheckboxComponent, IconComponent, ListPhotoComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {class: 'block border-b border-border-subtle last:border-b-0'},
  template: `
    <div [class]="rowClass()">
      @if (!shopping()) {
        <cmn-checkbox
          [checked]="row().item.checked"
          [label]="(row().item.checked ? 'Untick ' : 'Tick ') + row().item.text"
          (changed)="ticked.emit($event)"
        />
      }
      <!-- eslint-disable-next-line lifekit/no-raw-controls -- the row body is one button holding the photo, words and prices; cmn-button draws a labelled control -->
      <button
        [attr.aria-current]="selected() ? 'true' : null"
        [attr.aria-pressed]="shopping() ? row().item.checked : null"
        [attr.aria-label]="
          shopping() ? (row().item.checked ? 'Untick ' : 'Tick ') + row().item.text : null
        "
        (click)="shopping() ? ticked.emit(!row().item.checked) : opened.emit()"
        class="flex min-h-full min-w-0 flex-1 items-center gap-cmn-3 py-cmn-1 text-left"
        type="button"
      >
        @if (shopping()) {
          <span
            [class]="
              row().item.checked
                ? 'flex size-6 shrink-0 items-center justify-center rounded-cmn-sm bg-status-success text-surface-bg'
                : 'size-6 shrink-0 rounded-cmn-sm border-2 border-text-secondary'
            "
            aria-hidden="true"
          >
            @if (row().item.checked) {
              <cmn-icon name="Check" size="sm" />
            }
          </span>
        }
        <span [class]="dimmed() ? 'relative shrink-0 grayscale' : 'relative shrink-0'">
          <bk-list-photo [name]="row().item.text" [src]="row().item.imageUrl" small />
          <span
            [title]="'Added by ' + row().item.addedBy.name"
            class="absolute -right-cmn-1 -bottom-cmn-1 flex size-5 items-center justify-center rounded-full bg-text-secondary text-cmn-xs leading-none font-semibold text-surface-bg"
            aria-hidden="true"
            data-testid="adder"
          >
            {{ adder() }}
          </span>
        </span>
        <span class="min-w-0 flex-1">
          <span
            [class]="dimmed() ? 'text-text-secondary' : 'text-text-primary'"
            class="block text-cmn-base break-words"
          >
            {{ row().item.text }}
            @if (row().item.quantity) {
              <span class="ml-cmn-1 text-text-secondary">×{{ row().item.quantity }}</span>
            }
          </span>
          @if (row().productName || row().item.note || badge()) {
            <span class="flex flex-wrap gap-x-cmn-3 text-cmn-xs text-text-secondary">
              @if (row().productName; as name) {
                <span>{{ name }}</span>
              }
              @if (row().item.note; as note) {
                <span>{{ note }}</span>
              }
              @if (badge(); as text) {
                <span>{{ text }}</span>
              }
            </span>
          }
        </span>
        @if (row().prices.length) {
          <span
            class="flex shrink-0 flex-col items-end text-cmn-sm tabular-nums"
            data-testid="prices"
          >
            @for (cell of row().prices; track cell.shop) {
              <span
                [class]="cell.cheaper ? 'text-status-success' : 'text-text-secondary'"
                [attr.aria-label]="cell.name + ' ' + cell.text + (cell.cheaper ? ', cheaper' : '')"
                class="inline-flex items-center gap-cmn-1"
              >
                @if (cell.cheaper) {
                  <cmn-icon name="ArrowDown" size="sm" aria-hidden="true" />
                }
                {{ cell.text }}
              </span>
            }
          </span>
        }
      </button>
      @if (!shopping()) {
        <span class="ml-cmn-6 flex shrink-0 items-center">
          @if (guessable()) {
            <cmn-button
              [aria-label]="'Guess the product for ' + row().item.text"
              (clicked)="guess.emit()"
              variant="ghost"
              icon="Sparkles"
              >Guess</cmn-button
            >
          }
          <cmn-button
            [aria-label]="'More for ' + row().item.text"
            (clicked)="more.emit()"
            variant="ghost"
            icon="Ellipsis"
          />
        </span>
      }
    </div>
  `,
})
export class ListLineComponent {
  public readonly row = input.required<ListRow>();
  public readonly selected = input(false);
  public readonly shopping = input(false, {transform: booleanAttribute});
  /**
   * The line is set aside or ticked: its words step down to the secondary grade and its photo loses its colour, as
   * cmn-list-item-row [dimmed] does. Fading the row with opacity would put its small grey meta text under 4.5:1.
   */
  public readonly dimmed = input(false, {transform: booleanAttribute});
  /** A short word after the note: the shop a ticked line was bought at, or one it was not found at. */
  /** Guess can look up a product for this typed line. */
  public readonly guessable = input(false);
  public readonly badge = input<string | null>(null);

  public readonly ticked = output<boolean>();
  public readonly opened = output<void>();
  public readonly more = output<void>();
  public readonly guess = output<void>();

  protected readonly adder = computed(
    () => this.row().item.addedBy.name.trim().charAt(0).toUpperCase() || '?'
  );

  protected readonly rowClass = computed(
    () =>
      `flex items-center gap-cmn-3 px-cmn-4 ${this.shopping() ? 'min-h-16' : 'min-h-15 md:min-h-13'} ${
        this.selected() ? 'bg-surface-raised' : ''
      }`
  );
}
