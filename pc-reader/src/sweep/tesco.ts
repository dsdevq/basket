import { readAnchors, readItemList, readListingCategory, readNextPage } from './schema-org.ts';
import type { CatalogItem, Lane, Listing } from './types.ts';

const HOST = 'www.tesco.ie';

/**
 * UNVERIFIED AGAINST A LIVE TESCO PAGE. tesco.ie answers every automation-driven read of this reader with Akamai's "Access Denied"
 * (docs/decisions.md, "Tesco unreadable from the shop profile too" and "Tesco and Dunnes catalog sweeps: closed as not doable"), so no
 * live listing page has ever been seen. What follows is built from what the repository already records and from schema.org alone:
 *
 * - a product address is `/groceries/en-IE/products/<id>` or, as the shop now writes it, `/shop/en-IE/products/<id>` (one key; basket
 *   stores the `/groceries` form);
 * - the product pages carry schema.org markup (JSON-LD Product with an offer, a BreadcrumbList), so a listing page is assumed to
 *   carry its products as a schema.org `ItemList`, and a next page as `rel="next"`;
 * - the walk follows anchors under `/shop/en-IE/shop` or `/groceries/en-IE/shop`, the department and aisle pages, and nothing else.
 *
 * The first live run that gets past Akamai decides whether any of it holds. Until then the lane's job is the other half of its
 * contract: the first refusal stops the sweep and is recorded as a blocked sweep (see sweep.ts), never worked round.
 */
export const TESCO_SEEDS: readonly string[] = [`https://${HOST}/groceries/en-IE/shop`];

const PRODUCT_PATH = /^\/(?:shop|groceries)\/en-IE\/products\/(\d{4,12})$/i;
const CATEGORY_PATH = /^\/(?:shop|groceries)\/en-IE\/shop(?:\/|$)/i;

/** The `/groceries/en-IE/products/<id>` address of a product link, and its id; undefined for any other address. */
export function tescoProduct(href: string | undefined): { id: string; url: string } | undefined {
  if (!href) {
    return undefined;
  }
  try {
    const url = new URL(href);
    const id = url.protocol === 'https:' && url.hostname === HOST && url.port === '' ? PRODUCT_PATH.exec(url.pathname.replace(/\/+$/, ''))?.[1] : undefined;
    return id ? { id, url: `https://${HOST}/groceries/en-IE/products/${id}` } : undefined;
  } catch {
    return undefined;
  }
}

/** A listing address the walk may ask for: a department or aisle page on the shop's own host, with only its `page` number kept. */
export function tescoListingUrl(href: string): string | undefined {
  try {
    const url = new URL(href);
    if (url.protocol !== 'https:' || url.hostname !== HOST || url.port !== '' || !CATEGORY_PATH.test(url.pathname)) {
      return undefined;
    }
    const page = url.searchParams.get('page');
    return `https://${HOST}${url.pathname.replace(/\/+$/, '')}${page && /^\d{1,4}$/.test(page) ? `?page=${page}` : ''}`;
  } catch {
    return undefined;
  }
}

/** One listing page: its products (with the page's own category), and the aisles and next page to walk on to. */
export function parseTescoListing(html: string, url: string): Listing | undefined {
  const category = readListingCategory(html);
  const items: CatalogItem[] = [];
  for (const listed of readItemList(html)) {
    const product = tescoProduct(listed.url);
    if (!product || !listed.name) {
      continue;
    }
    const item: CatalogItem = { externalId: product.id, url: product.url, name: listed.name };
    if (listed.brand) {
      item.brand = listed.brand;
    }
    if (listed.gtin) {
      item.barcode = listed.gtin;
    }
    if (listed.price !== undefined) {
      item.price = listed.price;
    }
    if (listed.inStock !== undefined) {
      item.inStock = listed.inStock;
    }
    if (listed.image) {
      item.imageUrl = listed.image;
    }
    if (category) {
      item.category = category;
    }
    items.push(item);
  }

  // The next page first, so an aisle is finished before the walk moves on to another.
  const links = new Set<string>();
  const next = readNextPage(html, url);
  const nextUrl = next ? tescoListingUrl(next) : undefined;
  if (nextUrl) {
    links.add(nextUrl);
  }
  for (const anchor of readAnchors(html, url)) {
    const listing = tescoListingUrl(anchor);
    if (listing) {
      links.add(listing);
    }
  }
  return items.length === 0 && links.size === 0 ? undefined : { items, links: [...links] };
}

export const tescoLane: Lane = { store: 'tesco', seeds: TESCO_SEEDS, parse: parseTescoListing };

