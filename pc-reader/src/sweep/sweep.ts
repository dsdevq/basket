import { MAX_BATCH, type CloseOutcome, type PostOutcome } from '../ingest.ts';
import { detectBlock } from '../parse/block.ts';
import { MIN_GAP_MS } from '../run.ts';
import type { Page, StoreId } from '../types.ts';
import type { CatalogItem, Lane } from './types.ts';

/**
 * Pages one sweep may load. At the 5 s gap this is about 5.5 hours, well inside the 24 hours basket allows between a sweep's start
 * and its close; a shop with more pages than that is closed as it stands and basket's 90 percent guard decides what it means.
 */
export const MAX_PAGES = 4000;

/** Pages in a row that cannot be read before the sweep gives up on the shop instead of asking every remaining page. */
export const MAX_CONSECUTIVE_UNREADABLE = 10;

const KEPT_UNREADABLE = 20;

export interface SweepDeps {
  load(url: string): Promise<Page>;
  post(store: StoreId, items: CatalogItem[]): Promise<PostOutcome>;
  complete(store: StoreId, seen: number, startedAt: string): Promise<CloseOutcome>;
  reportBlocked(store: StoreId, startedAt: string, reason: string): Promise<{ status: number; error?: string }>;
  sleep(ms: number): Promise<void>;
  now(): number;
  log(line: string): void;
}

export interface SweepReport {
  store: StoreId;
  startedAt: string;
  /** Listing pages loaded (the refused one included). */
  pages: number;
  /** Distinct products the walk read. */
  listed: number;
  unreadable: { url: string; why: string }[];
  unreadableCount: number;
  /** Set when the shop refused or challenged this PC: the walk stopped at that page and nothing was retried. */
  blocked?: { url: string; why: string; notAsked: number; recorded: boolean; recordError?: string };
  /** Set when the walk stopped at MAX_PAGES with pages still to ask. */
  capped?: boolean;
  /** Set when the walk gave up on the shop after MAX_CONSECUTIVE_UNREADABLE pages in a row that it could not read. */
  gaveUp?: boolean;
  posted: { batches: number; accepted: number; rejected: Record<string, number>; error?: string };
  /** basket's answer when the sweep was closed; absent for a refused sweep (it is reported, not closed) and for a post that failed. */
  closed?: { outcome: string; guarded: boolean; discontinued: number };
  closeError?: string;
}

/**
 * One store's whole-catalog walk: from the lane's seeds, listing page after listing page, one at a time at least MIN_GAP_MS apart,
 * products posted in batches as they are read (a PC that shuts down mid-sweep has lost little).
 *
 * - The first refusal (the reader's own `detectBlock`: 403/429, Akamai "Access Denied", Cloudflare, CAPTCHA) ends the walk. It is not
 *   retried and not worked round. What was read before it is posted, and basket is told the sweep was refused, which writes the
 *   stalled row the Prices page shows; a refused sweep is never closed, so nothing is delisted on its account.
 * - Any other end (the walk ran out of pages, hit MAX_PAGES, or gave up on a shop it cannot read) closes the sweep with what was
 *   listed; basket's guard keeps a short sweep from delisting anything, and a sweep that listed nothing is recorded as failed.
 * - A refused batch (bad token, rate limit) stops the sweep and is reported; the next run is the retry.
 */
export async function sweepStore(lane: Lane, deps: SweepDeps, minGapMs = MIN_GAP_MS): Promise<SweepReport> {
  const startedAt = new Date(deps.now()).toISOString();
  const report: SweepReport = { store: lane.store, startedAt, pages: 0, listed: 0, unreadable: [], unreadableCount: 0, posted: { batches: 0, accepted: 0, rejected: {} } };
  const queue: string[] = [...lane.seeds];
  const queued = new Set(queue);
  const known = new Set<string>();
  let pending: CatalogItem[] = [];
  let lastLoad: number | undefined;
  let streak = 0;

  const flush = async (all: boolean): Promise<boolean> => {
    while (pending.length >= (all ? 1 : MAX_BATCH) && !report.posted.error) {
      const batch = pending.slice(0, MAX_BATCH);
      pending = pending.slice(MAX_BATCH);
      let outcome: PostOutcome;
      try {
        outcome = await deps.post(lane.store, batch);
      } catch (error) {
        report.posted.error = `did not post: ${error instanceof Error ? error.message : String(error)}`;
        break;
      }
      report.posted.batches++;
      report.posted.accepted += outcome.accepted;
      for (const refused of outcome.rejected) {
        const reason = refused.reason ?? 'rejected';
        report.posted.rejected[reason] = (report.posted.rejected[reason] ?? 0) + 1;
      }
      if (outcome.error) {
        report.posted.error = `HTTP ${outcome.status} ${outcome.error}`;
      }
    }
    if (report.posted.error) {
      deps.log(`${lane.store}: catalog post failed (${report.posted.error}); stopping ${lane.store} for this run`);
    }
    return !report.posted.error;
  };

  while (queue.length > 0 && report.pages < MAX_PAGES) {
    const url = queue.shift()!;
    if (lastLoad !== undefined) {
      const wait = lastLoad + minGapMs - deps.now();
      if (wait > 0) {
        await deps.sleep(wait);
      }
    }
    lastLoad = deps.now();
    report.pages++;

    let page: Page | undefined;
    let why: string | undefined;
    try {
      page = await deps.load(url);
    } catch (error) {
      why = `did not load: ${error instanceof Error ? error.message : String(error)}`;
    }

    const refusal = page ? detectBlock(page) : null;
    if (refusal) {
      report.blocked = { url, why: refusal, notAsked: queue.length, recorded: false };
      deps.log(`${lane.store}: catalog BLOCKED (${refusal}) at ${url}; stopping ${lane.store} for this run`);
      break;
    }

    const listing = page && !why ? (page.status >= 400 ? undefined : lane.parse(page.html, url)) : undefined;
    if (page && !why && !listing) {
      why = page.status >= 400 ? `HTTP ${page.status}` : 'no products or categories on the page';
    }
    if (!listing) {
      report.unreadableCount++;
      if (report.unreadable.length < KEPT_UNREADABLE) {
        report.unreadable.push({ url, why: why ?? 'unreadable' });
      }
      deps.log(`${lane.store}: catalog page unreadable (${why}) ${url}`);
      if (++streak >= MAX_CONSECUTIVE_UNREADABLE) {
        report.gaveUp = true;
        deps.log(`${lane.store}: ${streak} pages in a row unreadable; giving up on ${lane.store} for this run`);
        break;
      }
      continue;
    }
    streak = 0;

    for (const item of listing.items) {
      if (!known.has(item.externalId)) {
        known.add(item.externalId);
        pending.push(item);
      }
    }
    // Pages this page points to go to the front, in order, so one aisle is walked to its end before the next begins.
    const fresh = listing.links.filter((link) => !queued.has(link));
    fresh.forEach((link) => queued.add(link));
    queue.unshift(...fresh);
    deps.log(`${lane.store}: catalog page ${report.pages} (${listing.items.length} products, ${fresh.length} new pages, ${queue.length} waiting) ${url}`);

    if (pending.length >= MAX_BATCH && !(await flush(false))) {
      break;
    }
  }
  if (report.blocked === undefined && !report.gaveUp && queue.length > 0 && report.pages >= MAX_PAGES) {
    report.capped = true;
  }
  report.listed = known.size;

  const posting = await flush(true);
  if (!posting) {
    return report;
  }

  if (report.blocked) {
    const told = await deps.reportBlocked(lane.store, startedAt, report.blocked.why).catch((error: unknown) => ({ status: 0, error: error instanceof Error ? error.message : String(error) }));
    report.blocked.recorded = told.error === undefined;
    if (told.error) {
      report.blocked.recordError = told.error;
      deps.log(`${lane.store}: the blocked sweep was not recorded (${told.error})`);
    }
    return report;
  }

  const closed = await deps.complete(lane.store, report.listed, startedAt).catch((error: unknown): CloseOutcome => ({ status: 0, error: error instanceof Error ? error.message : String(error) }));
  if (closed.closed) {
    report.closed = closed.closed;
  } else {
    report.closeError = closed.error ?? `HTTP ${closed.status}`;
    deps.log(`${lane.store}: the sweep was not closed (${report.closeError})`);
  }
  return report;
}
