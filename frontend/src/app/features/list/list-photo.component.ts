import {NgOptimizedImage} from '@angular/common';
import {
  booleanAttribute,
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  signal,
} from '@angular/core';

/**
 * The thumbnail on a list row: the product's photo when the shop gave one. With no photo, or one that does not load, the
 * first letter stands in on the surface colour, as on a Shelf tile, so every row keeps the same leading edge.
 */
/** The row's thumbnail and the suggestion tile, in pixels. */
const SMALL_PX = 36;
const PX = 40;

@Component({
  selector: 'bk-list-photo',
  imports: [NgOptimizedImage],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {class: 'block shrink-0', 'aria-hidden': 'true'},
  template: `
    @if (photo(); as src) {
      <img
        [ngSrc]="src"
        [class]="boxClass()"
        [width]="px()"
        [height]="px()"
        (error)="failed.set(src)"
        alt=""
        referrerpolicy="no-referrer"
      />
    } @else {
      <div [class]="initialClass()">
        {{ initial() }}
      </div>
    }
  `,
})
export class ListPhotoComponent {
  public readonly name = input.required<string>();
  public readonly src = input<string | null>(null);
  /** The row's thumbnail is 36 px; the Shelf-style tile in the composer's suggestions is 40. */
  public readonly small = input(false, {transform: booleanAttribute});

  protected readonly px = computed(() => (this.small() ? SMALL_PX : PX));
  protected readonly boxClass = computed(
    () => `${this.small() ? 'size-9' : 'size-10'} rounded-cmn-md bg-surface-raised object-contain`
  );
  protected readonly initialClass = computed(
    () =>
      `flex ${this.small() ? 'size-9 text-cmn-base' : 'size-10 text-cmn-lg'} items-center justify-center rounded-cmn-md bg-surface-raised font-semibold text-text-secondary`
  );

  /** The address that failed to load, so a changed address is tried again. */
  protected readonly failed = signal<string | null>(null);

  protected readonly photo = computed(() => {
    const src = this.src();
    return src && src !== this.failed() ? src : null;
  });
  protected readonly initial = computed(() => this.name().trim().charAt(0).toUpperCase() || '?');
}
