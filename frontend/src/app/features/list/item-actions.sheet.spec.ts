import {signal} from '@angular/core';
import {TestBed} from '@angular/core/testing';
import {CMN_DRAWER_DATA, CmnDrawerRef} from '@lifekit-hq/ui';

import {IRELAND} from '../../core/region/region.fixture';
import type {StoreId} from '../prices/prices.model';
import {ItemActionsSheetComponent} from './item-actions.sheet';
import type {ListItem} from './list.model';
import {ListStore} from './list.store';

const ANNA = {id: 'u1', name: 'Anna'};

function item(over: Partial<ListItem> = {}): ListItem {
  return {
    id: 'a',
    text: 'Whole milk 2L',
    checked: false,
    addedAt: '2026-11-03T10:00:00Z',
    addedBy: ANNA,
    checkedAt: null,
    checkedBy: null,
    productId: null,
    store: null,
    imageUrl: null,
    boughtStore: null,
    quantity: null,
    note: null,
    unavailable: false,
    unavailableStore: null,
    ...over,
  };
}

async function render(
  line: ListItem,
  setBoughtStore = vi.fn().mockResolvedValue(true),
  setDetails = vi.fn().mockResolvedValue(true),
  setUnavailable = vi.fn().mockResolvedValue(true)
) {
  const ref = {close: vi.fn()};
  TestBed.configureTestingModule({
    providers: [
      {
        provide: ListStore,
        useValue: {items: signal([line]), setBoughtStore, setDetails, setUnavailable},
      },
      {provide: CmnDrawerRef, useValue: ref},
      {provide: CMN_DRAWER_DATA, useValue: {item: line}},
    ],
  });
  const fixture = TestBed.createComponent(ItemActionsSheetComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  const host = fixture.nativeElement as HTMLElement;
  const rows = () => Array.from(host.querySelectorAll('cmn-list-item-row'));
  const press = async (el: Element | undefined): Promise<void> => {
    (el as HTMLElement).click();
    await fixture.whenStable();
    fixture.detectChanges();
  };
  return {ref, host, rows, press, setBoughtStore, setDetails, setUnavailable, fixture};
}

describe('ItemActionsSheetComponent', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  const field = (host: HTMLElement, label: string): HTMLInputElement =>
    Array.from(host.querySelectorAll('cmn-form-field'))
      .find(f => (f.textContent ?? '').includes(label))
      ?.querySelector('input') as HTMLInputElement;
  const type = async (
    fixture: {detectChanges(): void; whenStable(): Promise<unknown>},
    input: HTMLInputElement,
    value: string
  ): Promise<void> => {
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    fixture.detectChanges();
  };
  const save = (host: HTMLElement) =>
    Array.from(host.querySelectorAll('button')).find(b =>
      (b.textContent ?? '').includes('Save')
    ) as HTMLButtonElement;

  it('shows the quantity and note and saves the edited ones', async () => {
    const {host, fixture, press, setDetails, ref} = await render(
      item({quantity: 6, note: 'strawberry'})
    );
    expect(field(host, 'Quantity').value).toBe('6');
    expect(field(host, 'Note').value).toBe('strawberry');

    await type(fixture, field(host, 'Quantity'), '12');
    await type(fixture, field(host, 'Note'), '  the green ones ');
    await press(save(host));

    expect(setDetails).toHaveBeenCalledWith(
      expect.objectContaining({id: 'a'}),
      12,
      'the green ones'
    );
    expect(ref.close).toHaveBeenCalled();
  });

  it('clears the quantity and note when the fields are emptied, and refuses a quantity out of range', async () => {
    const {host, fixture, press, setDetails} = await render(item({quantity: 6, note: 'x'}));

    await type(fixture, field(host, 'Quantity'), '100');
    expect(save(host).disabled).toBe(true);
    expect(host.textContent).toContain('whole number from 1 to 99');

    await type(fixture, field(host, 'Quantity'), '');
    await type(fixture, field(host, 'Note'), '');
    await press(save(host));
    expect(setDetails).toHaveBeenCalledWith(expect.objectContaining({id: 'a'}), null, null);
  });

  it('offers no shop for an item that is still to buy', async () => {
    const {rows, host} = await render(item());

    expect(rows()).toHaveLength(0);
    expect(host.textContent).not.toContain('Bought at');
  });

  it('offers to link a typed line to a product, and not a line that already is', async () => {
    const typed = await render(item());
    const buttons = (host: HTMLElement) =>
      Array.from(host.querySelectorAll('button')).map(b => (b.textContent ?? '').trim());
    expect(buttons(typed.host)).toContain('Link to a product');

    await typed.press(
      Array.from(typed.host.querySelectorAll('button')).find(b =>
        (b.textContent ?? '').includes('Link to a product')
      )
    );
    expect(typed.ref.close).toHaveBeenCalledWith('link');
    TestBed.resetTestingModule();

    const linked = await render(item({productId: 'p1'}));
    expect(buttons(linked.host)).not.toContain('Link to a product');
  });

  it('lists the two shops shown for a ticked item and marks the one it was bought at', async () => {
    const {rows} = await render(item({checked: true, boughtStore: 'aldi'}));
    const text = rows().map(row => (row.textContent ?? '').replace(/\s+/g, ' ').trim());

    expect(text.map(t => t.replace(' Bought here', ''))).toEqual(['Lidl', 'Aldi']);
    expect(text[1]).toContain('Bought here');
    expect(text.filter(t => t.includes('Bought here'))).toHaveLength(1);
  });

  it('marks no shop when none was recorded', async () => {
    const {host} = await render(item({checked: true}));

    expect(host.textContent).not.toContain('Bought here');
  });

  it('changes the shop and closes once the server took it', async () => {
    const line = item({checked: true, boughtStore: 'lidl'});
    const {rows, press, setBoughtStore, ref} = await render(line);

    await press(rows()[1]?.querySelector('button') ?? undefined);

    expect(setBoughtStore).toHaveBeenCalledWith(line, 'aldi' satisfies StoreId);
    expect(ref.close).toHaveBeenCalled();
  });

  it('stays open when the change did not go through', async () => {
    const {rows, press, ref} = await render(
      item({checked: true, boughtStore: 'lidl'}),
      vi.fn().mockResolvedValue(false)
    );

    await press(rows()[1]?.querySelector('button') ?? undefined);

    expect(ref.close).not.toHaveBeenCalled();
  });

  // The owner's ask: in the shop, a line that is not on the shelf is marked unavailable instead of deleted.
  describe('unavailable', () => {
    const button = (host: HTMLElement, label: string) =>
      Array.from(host.querySelectorAll('button')).find(b => (b.textContent ?? '').includes(label));

    it('offers Mark unavailable first on a line still to buy, and not on a ticked one', async () => {
      const open = await render(item());
      const labels = Array.from(open.host.querySelectorAll('button'))
        .map(b => (b.textContent ?? '').trim())
        .filter(Boolean);
      expect(labels[0]).toBe('Mark unavailable');

      await open.press(button(open.host, 'Mark unavailable'));
      expect(open.ref.close).toHaveBeenCalledWith('unavailable');
      TestBed.resetTestingModule();

      const ticked = await render(item({checked: true}));
      expect(button(ticked.host, 'Mark unavailable')).toBeUndefined();
    });

    it("lists the region's shops for an unavailable line, marks the one it was not at, and offers Mark available", async () => {
      const {rows, host, press, ref} = await render(
        item({unavailable: true, unavailableStore: 'aldi'})
      );
      const text = rows().map(row => (row.textContent ?? '').replace(/\s+/g, ' ').trim());

      expect(host.textContent).toContain('Unavailable at');
      expect(text.map(t => t.replace(' Unavailable here', ''))).toEqual(
        IRELAND.shops.filter(shop => shop.roles.includes('reader')).map(shop => shop.name)
      );
      expect(text.filter(t => t.includes('Unavailable here'))).toEqual(['Aldi Unavailable here']);
      expect(button(host, 'Mark unavailable')).toBeUndefined();

      await press(button(host, 'Mark available'));
      expect(ref.close).toHaveBeenCalledWith('available');
    });

    it('changes the shop it was not at and closes once the server took it', async () => {
      const line = item({unavailable: true, unavailableStore: null});
      const {rows, press, setUnavailable, ref} = await render(line);

      await press(rows()[0]?.querySelector('button') ?? undefined);

      expect(setUnavailable).toHaveBeenCalledWith(line, true, 'lidl' satisfies StoreId);
      expect(ref.close).toHaveBeenCalled();
    });
  });

  it('does nothing when the shop on record is chosen again', async () => {
    const {rows, press, setBoughtStore} = await render(item({checked: true, boughtStore: 'lidl'}));

    await press(rows()[0]?.querySelector('button') ?? undefined);

    expect(setBoughtStore).not.toHaveBeenCalled();
  });
});
