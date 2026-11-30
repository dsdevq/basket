import {compareSource} from './compare-source';
import type {Product, ProductStore} from './prices.model';

function entry(
  store: ProductStore['store'],
  name: string,
  catalogId?: string,
  confirmed = false
): ProductStore {
  return {
    store,
    name,
    readBy: 'nightly',
    price: null,
    lastPaid: null,
    listing: catalogId
      ? {
          url: `https://${store}.example.test/p`,
          title: null,
          checkedAt: null,
          error: null,
          imageUrl: null,
          catalogId,
          confirmed,
        }
      : null,
  };
}

const product = (stores: ProductStore[]): Product => ({id: 'p1', name: 'Milk', stores});

describe('compareSource', () => {
  it('is the first page a sweep has listed, a confirmed one before one that was only suggested', () => {
    expect(
      compareSource(
        product([entry('lidl', 'Lidl', 'c-lidl'), entry('aldi', 'Aldi', 'c-aldi', true)])
      )
    ).toEqual({catalogId: 'c-aldi', storeName: 'Aldi'});
    expect(
      compareSource(product([entry('tesco', 'Tesco'), entry('lidl', 'Lidl', 'c-lidl')]))
    ).toEqual({catalogId: 'c-lidl', storeName: 'Lidl'});
  });

  it('is null when none of its pages is in a shop catalog', () => {
    expect(compareSource(product([entry('tesco', 'Tesco'), entry('aldi', 'Aldi')]))).toBeNull();
    expect(compareSource(product([]))).toBeNull();
  });
});
