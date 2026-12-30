import type {Habit} from '../habits/habits.model';
import type {Price, Product, ProductStore, StoreId} from '../prices/prices.model';
import {aisleOf, BROWSE_PAGE, browseView, OTHER_AISLE} from './browse-format';

function price(best: number): Price {
  return {
    observedOn: '2026-11-05',
    state: 'current',
    price: best,
    wasPrice: null,
    loyaltyPrice: null,
    loyaltyScheme: null,
    promoText: null,
    validFrom: null,
    validUntil: null,
    best,
    inStock: true,
  };
}

function entry(store: StoreId, best: number | null, category: string | null = null): ProductStore {
  return {
    store,
    name: store[0]?.toUpperCase() + store.slice(1),
    listing:
      best === null && category === null
        ? null
        : {
            url: `https://example.test/${store}`,
            title: null,
            checkedAt: null,
            error: null,
            imageUrl: null,
            category,
          },
    price: best === null ? null : price(best),
    lastPaid: null,
  };
}

function product(id: string, name: string, stores: ProductStore[]): Product {
  return {id, name, stores};
}

function habit(productId: string, boughtIn: number, usual: boolean, recent: boolean): Habit {
  return {
    productId,
    name: productId,
    boughtIn,
    lastBoughtAt: '2026-11-05T12:00:00Z',
    usual,
    recent,
  };
}

// Categories as Lidl and Aldi write them: the outermost part first, parts joined with " > ".
const MILK = product('milk', 'Whole milk 2L', [
  entry('lidl', 1.29, 'Chilled Food > Milk'),
  entry('aldi', 1.19, 'Fresh > Dairy'),
]);
const BREAD = product('bread', 'Sliced pan', [
  entry('lidl', 1.0, 'Bakery > Bread'),
  entry('aldi', 1.85),
]);
const BUTTER = product('butter', 'Butter', [entry('aldi', 2.35, 'Chilled Food > Butter')]);
const EGGS = product('eggs', 'Eggs', [entry('lidl', 2.5)]);
const APPLES = product('apples', 'Apples', [entry('lidl', 1.5, 'Fruit')]);

describe('browse', () => {
  describe('aisleOf', () => {
    it("takes the outermost part of the main shop's category", () => {
      expect(aisleOf(MILK)).toBe('Chilled Food');
    });

    it('falls back to another shop that has a category, then to Other', () => {
      expect(aisleOf(BUTTER)).toBe('Chilled Food');
      expect(aisleOf(EGGS)).toBe(OTHER_AISLE);
    });
  });

  describe('browseView', () => {
    const habits = new Map([
      ['milk', habit('milk', 5, true, true)],
      ['bread', habit('bread', 1, false, true)],
      ['eggs', habit('eggs', 1, false, false)],
    ]);
    const all = [EGGS, MILK, APPLES, BUTTER, BREAD];

    it('shows the usual products as tiles and the other recently bought ones in the sideways row', () => {
      const view = browseView(all, habits, '', false, BROWSE_PAGE);

      expect(view.usual.map(t => t.product.id)).toEqual(['milk']);
      expect(view.recent.map(t => t.product.id)).toEqual(['bread']);
    });

    it('files products by aisle A to Z with Other last, and A to Z within an aisle', () => {
      const view = browseView(all, habits, '', false, BROWSE_PAGE);

      expect(view.sections.map(s => [s.aisle, s.tiles.map(t => t.product.name)])).toEqual([
        ['Bakery', ['Sliced pan']],
        ['Chilled Food', ['Butter', 'Whole milk 2L']],
        ['Fruit', ['Apples']],
        [OTHER_AISLE, ['Eggs']],
      ]);
    });

    it('puts Other last even when a named aisle sorts after it', () => {
      const crisps = product('crisps', 'Crisps', [entry('lidl', 1.2, 'Snacks > Crisps')]);

      const view = browseView([EGGS, crisps], habits, '', false, BROWSE_PAGE);

      expect(view.sections.map(s => s.aisle)).toEqual(['Snacks', OTHER_AISLE]);
    });

    it('cuts the shown products at the limit in that order and counts what is left', () => {
      const view = browseView(all, habits, '', false, 3);

      expect(view.shown).toBe(3);
      expect(view.total).toBe(5);
      expect(view.sections.map(s => s.aisle)).toEqual(['Bakery', 'Chilled Food']);
      expect(view.sections[1]?.total).toBe(2);
    });

    it('keeps only the products the second shop sells for less on the cheaper filter, in every part', () => {
      const view = browseView(all, habits, '', true, BROWSE_PAGE);

      expect(view.usual.map(t => t.product.id)).toEqual(['milk']);
      expect(view.recent).toEqual([]);
      expect(view.sections.flatMap(s => s.tiles.map(t => t.product.id))).toEqual(['milk']);
    });

    it('narrows the aisles by a typed search and leaves the habit rows out of it', () => {
      const view = browseView(all, habits, 'butter', false, BROWSE_PAGE);

      expect(view.usual).toEqual([]);
      expect(view.recent).toEqual([]);
      expect(view.sections.flatMap(s => s.tiles.map(t => t.product.id))).toEqual(['butter']);
    });
  });
});
