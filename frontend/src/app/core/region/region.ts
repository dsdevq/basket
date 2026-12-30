import {type EnvironmentProviders, provideAppInitializer, signal} from '@angular/core';

/** One shop a region offers, as `GET /api/region` names it. */
export interface RegionShop {
  readonly slug: string;
  readonly name: string;
  readonly loyaltyScheme: string;
  readonly urlExample: string;
  /** What the shop does for the household: `reader`, `card`, `receipts`. */
  readonly roles: readonly string[];
  /** The code the shop's card normally shows. */
  readonly cardFormat: 'code128' | 'qr';
  /** What to type when adding the card, as the shop calls it. */
  readonly cardHint: string;
}

/** The region this install runs in: the one place the time zone, culture, currency and shop names come from. */
export interface Region {
  readonly id: string;
  readonly name: string;
  readonly timeZone: string;
  readonly culture: string;
  readonly currencyCode: string;
  readonly currencySymbol: string;
  readonly mainShop: string;
  readonly secondShop: string;
  readonly shops: readonly RegionShop[];
}

const CACHE_KEY = 'basket.region';

/**
 * What stands in until a region has been read, and when none can be (signed out and never read on this device). It names
 * no country: a zone of UTC, the browser's own culture, no currency sign and no shops.
 */
const UNREAD: Region = {
  id: '',
  name: '',
  timeZone: 'UTC',
  culture: '',
  currencyCode: '',
  currencySymbol: '',
  mainShop: '',
  secondShop: '',
  shops: [],
};

/** A signal, so a screen drawn before the region arrives redraws its prices and shop names when it does. */
const current = signal<Region>(UNREAD);

export function setRegion(region: Region): void {
  current.set(region);
}

export function activeRegion(): Region {
  return current();
}

/** The culture for `Intl` and `toLocale*`; undefined lets the browser's own apply while no region is read. */
export function culture(): string | undefined {
  return current().culture || undefined;
}

/** The shop's name by its slug; a shop the region does not list (an old row's) is its slug with a capital. */
export function shopName(slug: string): string {
  return (
    current().shops.find(shop => shop.slug === slug)?.name ??
    slug.charAt(0).toUpperCase() + slug.slice(1)
  );
}

/** The slugs of the chosen shops with a nightly reader, which the app lists and compares, the main shop first. */
export function shownShops(): readonly string[] {
  return current()
    .shops.filter(shop => shop.roles.includes('reader'))
    .map(shop => shop.slug);
}

/** The chosen shops that take a loyalty card, in the region's order. */
export function cardShops(): readonly RegionShop[] {
  return current().shops.filter(shop => shop.roles.includes('card'));
}

function isRegion(value: unknown): value is Region {
  const candidate = value as Partial<Region> | null;
  return (
    typeof candidate?.id === 'string' &&
    typeof candidate.timeZone === 'string' &&
    typeof candidate.culture === 'string' &&
    typeof candidate.currencySymbol === 'string' &&
    Array.isArray(candidate.shops)
  );
}

function cached(): Region | null {
  try {
    const stored: unknown = JSON.parse(localStorage.getItem(CACHE_KEY) ?? 'null');
    return isRegion(stored) ? stored : null;
  } catch {
    return null;
  }
}

function useCached(): void {
  const last = cached();
  if (last) {
    setRegion(last);
  }
}

/**
 * Reads the region from the server. A plain `fetch`, since a signed-out visit would get a 401 that the session
 * interceptor treats as an ended session. A device that cannot reach the server keeps the region it last read, so the
 * offline list still shows its prices.
 */
export async function loadRegion(): Promise<void> {
  try {
    const response = await fetch('/api/region', {credentials: 'same-origin'});
    if (response.ok) {
      const body: unknown = await response.json();
      if (isRegion(body)) {
        setRegion(body);
        localStorage.setItem(CACHE_KEY, JSON.stringify(body));
        return;
      }
    }
  } catch {
    // Offline: fall through to what the device last read.
  }
  useCached();
}

/**
 * The device's last region applies at once and the server's follows without holding the first paint: a slow or absent
 * server never blanks the app. Screens read the region through a signal, so they redraw when the answer comes.
 */
export function provideRegion(): EnvironmentProviders {
  return provideAppInitializer(() => {
    useCached();
    void loadRegion();
  });
}
