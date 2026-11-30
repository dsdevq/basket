import type { StoreId } from '../types.ts';

/** One catalog product in the shape `POST /api/ingest/catalog` takes. Absent fields are left out, never sent as null. */
export interface CatalogItem {
  /** The shop's own product id; with the store it is the product's identity in basket's catalog. */
  externalId: string;
  url: string;
  name: string;
  brand?: string;
  sizeText?: string;
  unitPrice?: number;
  unitPriceBasis?: string;
  /** A valid GTIN only: basket drops anything else, and a wrong barcode is worse than none. */
  barcode?: string;
  /** The category path, outermost first, " > " between ("Fresh Food > Milk"). */
  category?: string;
  imageUrl?: string;
  price?: number;
  wasPrice?: number;
  loyaltyPrice?: number;
  loyaltyScheme?: string;
  promoText?: string;
  validFrom?: string;
  validUntil?: string;
  inStock?: boolean;
}

/** What one listing page amounts to: the products on it and the pages worth walking on from it. */
export interface Listing {
  items: CatalogItem[];
  /** Sub-category and next-page addresses, already absolute and already limited to what the lane follows. */
  links: string[];
}

/** One store's catalog reader: where the walk starts, and how a listing page is read. Knows nothing of the browser. */
export interface Lane {
  store: StoreId;
  /** The addresses the walk starts from. */
  seeds: readonly string[];
  /** The page's products and onward links, or undefined when it holds neither (a page this lane does not understand). */
  parse(html: string, url: string): Listing | undefined;
}
