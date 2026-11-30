import { parse } from 'node-html-parser';
import { readCategory, toImageUrl, toMoney } from '../parse/jsonld.ts';

/** A schema.org Product as a listing page carries it inside an `ItemList`, before a store's lane makes a catalog item of it. */
export interface ListedProduct {
  name?: string;
  url?: string;
  brand?: string;
  image?: string;
  price?: number;
  inStock?: boolean;
  gtin?: string;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim() ? value.trim() : undefined;
}

function firstImage(value: unknown): string | undefined {
  if (Array.isArray(value)) {
    return value.map(firstImage).find((found) => found !== undefined);
  }
  return isRecord(value) ? toImageUrl(value['url']) : toImageUrl(value);
}

function firstOffer(offers: unknown): Record<string, unknown> | undefined {
  if (Array.isArray(offers)) {
    return offers.find(isRecord);
  }
  return isRecord(offers) ? (Array.isArray(offers['offers']) ? offers['offers'].find(isRecord) : offers) : undefined;
}

function toProduct(node: Record<string, unknown>): ListedProduct {
  const offer = firstOffer(node['offers']);
  const availability = offer ? text(offer['availability']) : undefined;
  const brand = isRecord(node['brand']) ? text(node['brand']['name']) : text(node['brand']);
  const gtin = ['gtin', 'gtin14', 'gtin13', 'gtin12', 'gtin8'].map((key) => text(node[key])).find((value) => value && /^\d{8,14}$/.test(value));
  const price = offer ? toMoney(offer['price'] ?? (isRecord(offer['priceSpecification']) ? offer['priceSpecification']['price'] : undefined)) : undefined;
  const product: ListedProduct = {};
  const set = <K extends keyof ListedProduct>(key: K, value: ListedProduct[K] | undefined): void => {
    if (value !== undefined) {
      product[key] = value;
    }
  };
  set('name', text(node['name']));
  set('url', text(node['url']) ?? (isRecord(node['offers']) ? text(node['offers']['url']) : undefined));
  set('brand', brand);
  set('image', firstImage(node['image']));
  set('price', price);
  set('gtin', gtin);
  if (availability) {
    set('inStock', /InStock|LimitedAvailability|InStoreOnly|OnlineOnly/i.test(availability) ? true : /OutOfStock|SoldOut|Discontinued/i.test(availability) ? false : undefined);
  }
  return product;
}

function isType(node: Record<string, unknown>, wanted: string): boolean {
  const type = node['@type'];
  return type === wanted || (Array.isArray(type) && type.includes(wanted));
}

function collect(node: unknown, found: ListedProduct[]): void {
  if (Array.isArray(node)) {
    node.forEach((child) => collect(child, found));
    return;
  }
  if (!isRecord(node)) {
    return;
  }
  if (node['@graph']) {
    collect(node['@graph'], found);
  }
  if (isType(node, 'ItemList') && Array.isArray(node['itemListElement'])) {
    for (const entry of node['itemListElement']) {
      // Either the Product itself, or a ListItem wrapping it in `item`.
      const candidate = isRecord(entry) && isRecord(entry['item']) ? entry['item'] : entry;
      if (isRecord(candidate) && isType(candidate, 'Product')) {
        found.push(toProduct(candidate));
      }
    }
  }
}

/**
 * The products a listing page's schema.org `ItemList` JSON-LD blocks hold, in page order. Only structured data is read: nothing is
 * taken from the visible text, so a carousel, a banner or a footer with offers of its own cannot add a product.
 */
export function readItemList(html: string): ListedProduct[] {
  const found: ListedProduct[] = [];
  for (const script of parse(html).querySelectorAll('script[type="application/ld+json"]')) {
    try {
      collect(JSON.parse(script.textContent), found);
    } catch {
      // A block that is not JSON is not a list.
    }
  }
  return found;
}

/** Every anchor's address on the page, resolved against the page's own. */
export function readAnchors(html: string, base: string): string[] {
  const links: string[] = [];
  for (const anchor of parse(html).querySelectorAll('a[href]')) {
    const href = anchor.getAttribute('href');
    if (!href) {
      continue;
    }
    try {
      links.push(new URL(href, base).href);
    } catch {
      // Not an address.
    }
  }
  return links;
}

/** The page's own "next page" address (`rel="next"` on a link or an anchor), or undefined on the last page. */
export function readNextPage(html: string, base: string): string | undefined {
  const next = parse(html).querySelector('link[rel~="next"], a[rel~="next"]')?.getAttribute('href');
  if (!next) {
    return undefined;
  }
  try {
    return new URL(next, base).href;
  } catch {
    return undefined;
  }
}

/** The listing page's category path from its schema.org breadcrumb, the current category's own crumb included. */
export function readListingCategory(html: string): string | undefined {
  // An empty address matches no crumb, so the last crumb (this very category) is kept; on a product page it would be dropped.
  return readCategory(html, '');
}
