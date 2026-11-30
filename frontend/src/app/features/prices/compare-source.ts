import type {Product} from './prices.model';

/**
 * The catalog row a shelf product's equivalents are looked up from: the first of its shop pages that a sweep has listed, a page a
 * person confirmed before one that was only suggested. Null when none of its pages is in a shop catalog (yet).
 */
export function compareSource(
  product: Product
): {readonly catalogId: string; readonly storeName: string} | null {
  const linked = product.stores.filter(entry => entry.listing?.catalogId);
  const pick = linked.find(entry => entry.listing?.confirmed) ?? linked[0];
  return pick?.listing?.catalogId
    ? {catalogId: pick.listing.catalogId, storeName: pick.name}
    : null;
}
