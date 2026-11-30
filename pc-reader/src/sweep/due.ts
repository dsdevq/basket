/** A completed catalog sweep is repeated about weekly; basket calls a PC-read catalog stale after 9 days (`CatalogHealth.PcStaleDays`). */
export const CATALOG_EVERY_DAYS = 7;

const MS_PER_DAY = 86_400_000;

/**
 * Whether a store's catalog is due, from the local day (YYYY-MM-DD) of its last *completed* sweep. A sweep that was refused or
 * failed is never stamped, so a refused store is asked again at the next daily trigger: one page load, and another stalled row.
 */
export function catalogDue(lastDay: string | undefined, today: string): boolean {
  if (!lastDay || !/^\d{4}-\d{2}-\d{2}$/.test(lastDay)) {
    return true;
  }
  const days = (Date.parse(`${today}T00:00:00Z`) - Date.parse(`${lastDay}T00:00:00Z`)) / MS_PER_DAY;
  return !(days >= 0 && days < CATALOG_EVERY_DAYS);
}

/** A sweep that listed products and was closed (basket's run row `Ok` or `Partial`) counts as done; anything else is retried tomorrow. */
export function sweepCompleted(report: { blocked?: unknown; gaveUp?: boolean; closed?: { outcome: string }; posted: { error?: string }; listed: number }): boolean {
  return !report.blocked && !report.gaveUp && !report.posted.error && report.listed > 0 && report.closed !== undefined && report.closed.outcome === 'Ok';
}
