import {money, shortDate} from '../prices/price-format';
import type {CatalogComparison, CatalogItem, ComparisonFlag} from './catalog.model';

/** What a result row shows on the right: the best price today, else what the shop says instead. Empty when no price was ever read. */
export function catalogPrice(item: CatalogItem): string {
  const price = item.price;
  if (!price) {
    return '';
  }
  switch (price.state) {
    case 'current':
      return price.inStock ? money(price.best) : 'Out of stock';
    case 'upcoming':
      return `from ${shortDate(price.validFrom)}`;
    case 'ended':
      return 'ended';
    default:
      return 'no price';
  }
}

/** The line under the name: the brand (when the name does not already say it), the size, and the shop's own price per unit. */
export function catalogDetail(item: CatalogItem): string {
  const brand = item.brand?.trim();
  const parts: string[] = [];
  if (brand && !item.name.toLowerCase().includes(brand.toLowerCase())) {
    parts.push(brand);
  }
  if (item.sizeText) {
    parts.push(item.sizeText);
  }
  if (item.unitPrice !== null && item.unitPriceBasis) {
    parts.push(`${money(item.unitPrice)} / ${item.unitPriceBasis}`);
  }
  return parts.join(' · ');
}

function flagWords(flag: ComparisonFlag): string {
  switch (flag) {
    case 'stale':
      return 'not listed lately';
    case 'out_of_stock':
      return 'out of stock';
    case 'no_price':
      return 'no current price';
    case 'no_size':
      return 'size unknown';
    case 'other_unit':
      return 'sold by another unit';
  }
}
/**
 * One equivalent's comparison in words, the unit price first: "€0.98 / l · 2 l · €0.30 / l cheaper", then why a figure cannot be
 * compared ("size unknown", "out of stock"). The unit price is basket's own, worked out from the parsed size so shops share one unit.
 */
export function comparisonLine(comparison: CatalogComparison): string {
  const parts: string[] = [];
  if (comparison.unitPrice !== null && comparison.unit) {
    parts.push(`${money(comparison.unitPrice)} / ${comparison.unit}`);
  }
  if (comparison.pack) {
    parts.push(comparison.pack);
  }
  const {difference, unit} = comparison;
  if (difference !== null && unit) {
    parts.push(
      difference === 0
        ? 'same per ' + unit
        : `${money(Math.abs(difference))} / ${unit} ${difference < 0 ? 'cheaper' : 'dearer'}`
    );
  }
  for (const flag of comparison.flags) {
    parts.push(flagWords(flag));
  }
  return parts.join(' · ');
}
