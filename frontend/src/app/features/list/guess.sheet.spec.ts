import {signal} from '@angular/core';
import {TestBed} from '@angular/core/testing';
import {CMN_DRAWER_DATA, CmnDrawerRef} from '@lifekit-hq/ui';

import type {CatalogItem} from '../catalog/catalog.model';
import type {Product} from '../prices/prices.model';
import {PricesStore} from '../prices/prices.store';
import {GuessSheetComponent} from './guess.sheet';
import {ListApi} from './list.api';
import type {Guess, GuessProduct, ListItem} from './list.model';
import {ListStore} from './list.store';

const LINE: ListItem = {
  id: 'l1',
  text: 'zorbel juice',
  checked: false,
  addedAt: '2026-11-03T10:00:00Z',
  addedBy: {id: 'u1', name: 'Anna'},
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
};

function catalog(id: string, store: 'lidl' | 'aldi', name: string): CatalogItem {
  return {
    id,
    store,
    storeName: store === 'lidl' ? 'Lidl' : 'Aldi',
    name,
    brand: null,
    sizeText: '1 l',
    unitPrice: null,
    unitPriceBasis: null,
    imageUrl: null,
    url: `https://example.test/${id}`,
    price: null,
    lastSeenAt: '2026-11-14T03:00:00Z',
  };
}

const JUICE: GuessProduct = {
  name: 'Zorbel Juice 1L',
  productId: null,
  catalog: catalog('c1', 'lidl', 'Zorbel Juice 1L'),
};
const DRINK: GuessProduct = {
  name: 'Zorbel Juice Drink 1L',
  productId: 'shelf-drink',
  catalog: catalog('c3', 'aldi', 'Zorbel Juice Drink 1L'),
};

async function render(
  answer: Guess | Error,
  over: {addFromCatalog?: boolean; shelf?: Product[]} = {}
) {
  const ref = {close: vi.fn()};
  const guess = vi
    .fn()
    .mockImplementation(() =>
      answer instanceof Error ? Promise.reject(answer) : Promise.resolve(answer)
    );
  const linkProduct = vi.fn().mockResolvedValue(true);
  const shelf = signal<Product[]>(over.shelf ?? []);
  const addFromCatalog = vi.fn().mockImplementation(() => {
    shelf.set([{id: 'new-product', name: JUICE.name, stores: []}]);
    return Promise.resolve(over.addFromCatalog ?? true);
  });
  const load = vi.fn().mockResolvedValue(undefined);
  TestBed.configureTestingModule({
    providers: [
      {provide: ListApi, useValue: {guess}},
      {provide: ListStore, useValue: {linkProduct}},
      {provide: PricesStore, useValue: {products: shelf, addFromCatalog, load}},
      {provide: CmnDrawerRef, useValue: ref},
      {provide: CMN_DRAWER_DATA, useValue: {item: LINE}},
    ],
  });
  const fixture = TestBed.createComponent(GuessSheetComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  const host = fixture.nativeElement as HTMLElement;
  const press = async (el: Element | null | undefined): Promise<void> => {
    (el as HTMLElement).click();
    await fixture.whenStable();
    fixture.detectChanges();
  };
  const buttonLabelled = (text: string) =>
    Array.from(host.querySelectorAll('button')).find(b => (b.textContent ?? '').includes(text));
  return {host, ref, guess, linkProduct, addFromCatalog, load, press, buttonLabelled};
}

describe('GuessSheetComponent', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('asks the server once for the line and lists the best guess first, marked, then the others', async () => {
    const {host, guess} = await render({best: JUICE, others: [DRINK], cached: false});

    expect(guess).toHaveBeenCalledExactlyOnceWith('l1');
    const rows = Array.from(host.querySelectorAll('cmn-list-item-row')).map(
      row => row.textContent ?? ''
    );
    expect(rows).toHaveLength(2);
    expect(rows[0]).toContain('Zorbel Juice 1L');
    expect(rows[0]).toContain('Best guess');
    expect(rows[1]).toContain('Zorbel Juice Drink 1L');
    expect(rows[1]).toContain('Aldi');
    expect(rows[1]).not.toContain('Best guess');
  });

  it('links a Shelf product at once and saves the line words as its name', async () => {
    const {press, host, linkProduct, ref} = await render({
      best: null,
      others: [DRINK],
      cached: false,
    });

    await press(host.querySelector('cmn-list-item-row button'));

    expect(linkProduct).toHaveBeenCalledWith(LINE, 'shelf-drink', true);
    expect(ref.close).toHaveBeenCalledWith(true);
  });

  it('puts a catalogue product on the Shelf first, then links the line to it', async () => {
    const {press, host, addFromCatalog, linkProduct, ref} = await render({
      best: JUICE,
      others: [],
      cached: false,
    });

    await press(host.querySelector('cmn-list-item-row button'));

    expect(addFromCatalog).toHaveBeenCalledWith(JUICE.catalog);
    expect(linkProduct).toHaveBeenCalledWith(LINE, 'new-product', true);
    expect(ref.close).toHaveBeenCalledWith(true);
  });

  it('leaves the line as typed when the product cannot be put on the Shelf', async () => {
    const {press, host, linkProduct, ref} = await render(
      {best: JUICE, others: [], cached: false},
      {addFromCatalog: false}
    );

    await press(host.querySelector('cmn-list-item-row button'));

    expect(linkProduct).not.toHaveBeenCalled();
    expect(ref.close).not.toHaveBeenCalled();
  });

  it('keeps the line as typed on None of these', async () => {
    const {press, buttonLabelled, linkProduct, ref} = await render({
      best: JUICE,
      others: [],
      cached: false,
    });

    await press(buttonLabelled('None of these'));

    expect(linkProduct).not.toHaveBeenCalled();
    expect(ref.close).toHaveBeenCalledWith(false);
  });

  it('says so when nothing fits and offers to keep the line as typed', async () => {
    const {host, buttonLabelled} = await render({best: null, others: [], cached: false});

    expect(host.querySelector('[data-testid="guess-none"]')?.textContent).toContain(
      'found nothing'
    );
    expect(buttonLabelled('Keep as typed')).toBeDefined();
  });

  it('shows the server words when it refuses, and asks again on Try again', async () => {
    const refusal = Object.assign(new Error('refused'), {
      error: {message: 'Guess has reached today’s limit. Try again tomorrow.'},
    });
    const {host, guess, press, buttonLabelled} = await render(refusal);

    expect(host.textContent).toContain('today’s limit');
    await press(buttonLabelled('Try again'));

    expect(guess).toHaveBeenCalledTimes(2);
  });
});
