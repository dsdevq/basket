import {Injectable, signal} from '@angular/core';

import type {ListGrouping, ListPrices} from './list-view';

const KEY = 'basket.list-view';

const PRICES: readonly ListPrices[] = ['both', 'best', 'none'];
const GROUPING: readonly ListGrouping[] = ['aisle', 'added'];

interface Stored {
  readonly list_prices: ListPrices;
  readonly list_grouping: ListGrouping;
}

function read(): Stored {
  try {
    const stored = JSON.parse(localStorage.getItem(KEY) ?? 'null') as Partial<Stored> | null;
    return {
      list_prices: PRICES.find(value => value === stored?.list_prices) ?? 'both',
      list_grouping: GROUPING.find(value => value === stored?.list_grouping) ?? 'aisle',
    };
  } catch {
    return {list_prices: 'both', list_grouping: 'aisle'};
  }
}

/**
 * How this device draws the list: which prices a row shows (`list_prices`) and how rows are grouped (`list_grouping`). A device
 * choice kept in local storage, not the household's: the phone in the shop and the PC at home can differ.
 */
@Injectable({providedIn: 'root'})
export class ListViewSettings {
  private readonly initial = read();
  public readonly prices = signal<ListPrices>(this.initial.list_prices);
  public readonly grouping = signal<ListGrouping>(this.initial.list_grouping);

  /** A value no option has leaves the choice as it was. */
  public setPrices(value: string): void {
    const chosen = PRICES.find(option => option === value);
    if (chosen) {
      this.prices.set(chosen);
      this.save();
    }
  }

  public setGrouping(value: string): void {
    const chosen = GROUPING.find(option => option === value);
    if (chosen) {
      this.grouping.set(chosen);
      this.save();
    }
  }

  private save(): void {
    const stored: Stored = {list_prices: this.prices(), list_grouping: this.grouping()};
    try {
      localStorage.setItem(KEY, JSON.stringify(stored));
    } catch {
      // Storage is full or blocked: the choice holds until the page closes.
    }
  }
}
