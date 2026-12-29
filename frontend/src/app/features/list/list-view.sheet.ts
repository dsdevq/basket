import {ChangeDetectionStrategy, Component, inject} from '@angular/core';
import {SegmentedComponent, type SegmentedOption} from '@lifekit-hq/ui';

import {ListViewSettings} from './list-view.settings';

const PRICE_OPTIONS: readonly SegmentedOption[] = [
  {value: 'both', label: 'Both shops'},
  {value: 'best', label: 'Cheaper only'},
  {value: 'none', label: 'None'},
];

const GROUP_OPTIONS: readonly SegmentedOption[] = [
  {value: 'aisle', label: 'By aisle'},
  {value: 'added', label: 'As added'},
];

/** The two ways to draw the list on this device: which prices a row shows and how rows are grouped. */
@Component({
  selector: 'bk-list-view-sheet',
  imports: [SegmentedComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="flex flex-col gap-cmn-4 px-cmn-6 pt-cmn-4 pb-cmn-6">
      <div class="flex flex-col gap-cmn-2">
        <p class="text-cmn-sm text-text-secondary">Prices on lines</p>
        <cmn-segmented
          [options]="priceOptions"
          [value]="view.prices()"
          (valueChange)="view.setPrices($event)"
          label="Prices on lines"
        />
      </div>
      <div class="flex flex-col gap-cmn-2">
        <p class="text-cmn-sm text-text-secondary">Group lines</p>
        <cmn-segmented
          [options]="groupOptions"
          [value]="view.grouping()"
          (valueChange)="view.setGrouping($event)"
          label="Group lines"
        />
      </div>
    </div>
  `,
})
export class ListViewSheetComponent {
  protected readonly view = inject(ListViewSettings);
  protected readonly priceOptions = PRICE_OPTIONS;
  protected readonly groupOptions = GROUP_OPTIONS;
}
