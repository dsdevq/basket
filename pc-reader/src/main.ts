import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { openBrowser } from './browser.ts';
import { fetchCatalogWorkList, resolveWorkList } from './catalog.ts';
import { loadConfig, stateDir } from './config.ts';
import { bearerSource } from './fleet.ts';
import { completeSweep, postBatch, postCatalogBatch, reportBlockedSweep } from './ingest.ts';
import { run } from './run.ts';
import { catalogDue, sweepCompleted } from './sweep/due.ts';
import { sweepStore, type SweepReport } from './sweep/sweep.ts';
import { tescoLane } from './sweep/tesco.ts';
import type { Lane } from './sweep/types.ts';
import { CATALOG_STORES, type StoreId } from './types.ts';
import { loadWorkList, parseStoreArg } from './worklist.ts';

/** The lanes by store: one catalog reader per shop, each its own walk (`src/sweep/<store>.ts`). */
const LANES: Partial<Record<StoreId, Lane>> = { tesco: tescoLane };

const today = (): string => {
  const now = new Date();
  const two = (n: number): string => String(n).padStart(2, '0');
  return `${now.getFullYear()}-${two(now.getMonth() + 1)}-${two(now.getDate())}`;
};

const stampFile = (store: StoreId): string => join(stateDir(), `last-catalog-${store}`);

function readStamp(store: StoreId): string | undefined {
  try {
    return readFileSync(stampFile(store), 'utf8').trim();
  } catch {
    return undefined;
  }
}

function writeStamp(store: StoreId, day: string): void {
  mkdirSync(stateDir(), { recursive: true });
  writeFileSync(stampFile(store), `${day}\n`);
}

/**
 * Exit code: 0 every page read and accepted, 1 the run could not start or a post failed outright, 2 the run finished
 * but a store was blocked or some page was unreadable or refused (a refused catalog walk included: that is a normal outcome,
 * recorded in basket as a stalled row).
 */
async function main(): Promise<number> {
  const config = loadConfig();
  const argv = process.argv.slice(2);
  const forced = argv.includes('--catalog');
  const only = parseStoreArg(argv.filter((arg) => arg !== '--catalog'));
  const bearer = bearerSource(config.auth);

  const shelf =
    forced
      ? []
      : await resolveWorkList({
          catalog: config.auth.kind === 'fleet' ? () => fetchCatalogWorkList(config.origin, bearer) : undefined,
          file: () => loadWorkList(config.urlsFile),
          log: (line) => console.error(line),
        });
  const items = only ? shelf.filter((item) => item.store === only) : shelf;

  // A forced catalog run (`--catalog`) walks now; the daily run walks a store only when its last completed sweep is a week old.
  const walks = CATALOG_STORES.filter((store) => (!only || store === only) && LANES[store] && (forced || catalogDue(readStamp(store), today())));

  if (items.length === 0 && walks.length === 0) {
    console.error(`No ${only ? `${only} ` : ''}pages to read (the page list is empty${forced ? '' : ', no catalog walk is due'}).`);
    return only ? 1 : 0;
  }

  const browser = await openBrowser({ profileDir: config.profileDir, channel: config.channel, headless: config.headless });
  try {
    const sleep = (ms: number): Promise<void> => new Promise((done) => setTimeout(done, ms));
    const log = (line: string): void => console.error(line);
    const reports = await run(items, {
      load: (url) => browser.load(url),
      post: async (readings) => postBatch(config.origin, await bearer(), readings),
      sleep,
      now: () => Date.now(),
      log,
    });

    const catalog: SweepReport[] = [];
    for (const store of walks) {
      const walk = LANES[store]!;
      const report = await sweepStore(walk, {
        load: (url) => browser.load(url),
        post: async (target, batch) => postCatalogBatch(config.origin, await bearer(), target, batch),
        complete: async (target, seen, startedAt) => completeSweep(config.origin, await bearer(), target, seen, startedAt),
        reportBlocked: async (target, startedAt, reason) => reportBlockedSweep(config.origin, await bearer(), target, startedAt, reason),
        sleep,
        now: () => Date.now(),
        log,
      });
      if (sweepCompleted(report)) {
        writeStamp(store, today());
      }
      catalog.push(report);
    }
    console.log(JSON.stringify({ finishedAt: new Date().toISOString(), stores: reports, catalog }, null, 2));

    if (reports.some((r) => r.posted.error) || catalog.some((c) => c.posted.error)) {
      return 1;
    }
    const clean =
      reports.every((r) => !r.blocked && r.unreadable.length === 0 && r.posted.rejected.length === 0) &&
      catalog.every((c) => !c.blocked && !c.gaveUp && !c.closeError && c.unreadableCount === 0 && Object.keys(c.posted.rejected).length === 0);
    return clean ? 0 : 2;
  } finally {
    await browser.close();
  }
}

main().then(
  (code) => {
    process.exitCode = code;
  },
  (error: unknown) => {
    console.error(error instanceof Error ? error.message : String(error));
    process.exitCode = 1;
  },
);
