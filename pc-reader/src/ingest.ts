import type { CatalogItem } from './sweep/types.ts';
import type { Reading, StoreId } from './types.ts';

/** The server's per-batch cap (`PriceIngest.MaxBatch`). */
export const MAX_BATCH = 200;

export interface IngestItemResult {
  index: number;
  accepted: boolean;
  reason: string | null;
}

export interface PostOutcome {
  /** HTTP status of the answer. */
  status: number;
  accepted: number;
  rejected: IngestItemResult[];
  /** Set when the batch as a whole was refused (401, 413, 429, ...), with what the server said. */
  error?: string;
}

/**
 * One POST to the write-only ingest endpoint. A refusal is reported, never retried: the next run is the retry.
 * The token goes only in the Authorization header and never into a message.
 */
export async function postBatch(origin: string, token: string, readings: Reading[], fetchImpl: typeof fetch = fetch): Promise<PostOutcome> {
  const response = await fetchImpl(new URL('/api/ingest/prices', origin), {
    method: 'POST',
    headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json' },
    body: JSON.stringify({ prices: readings }),
  });
  const body: unknown = await response.json().catch(() => undefined);
  const results = isResults(body) ? body.results : [];
  const accepted = results.filter((r) => r.accepted).length;
  const outcome: PostOutcome = { status: response.status, accepted, rejected: results.filter((r) => !r.accepted) };
  // 200 and 422 both carry per-reading results; anything else is the whole batch being refused.
  if (!(response.status === 200 || (response.status === 422 && isResults(body)))) {
    outcome.error = describe(body) ?? `HTTP ${response.status}`;
  }
  return outcome;
}

async function postJson(origin: string, path: string, token: string, body: unknown, fetchImpl: typeof fetch): Promise<{ status: number; body: unknown }> {
  const response = await fetchImpl(new URL(path, origin), {
    method: 'POST',
    headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json' },
    body: JSON.stringify(body),
  });
  return { status: response.status, body: await response.json().catch(() => undefined) };
}

/** One POST of catalog products to `/api/ingest/catalog`: the same door, limits and answer as `postBatch`. A refusal is never retried. */
export async function postCatalogBatch(origin: string, token: string, store: StoreId, items: CatalogItem[], fetchImpl: typeof fetch = fetch): Promise<PostOutcome> {
  const { status, body } = await postJson(origin, '/api/ingest/catalog', token, { store, items }, fetchImpl);
  const results = isResults(body) ? body.results : [];
  const outcome: PostOutcome = { status, accepted: results.filter((r) => r.accepted).length, rejected: results.filter((r) => !r.accepted) };
  if (!(status === 200 || (status === 422 && isResults(body)))) {
    outcome.error = describe(body) ?? `HTTP ${status}`;
  }
  return outcome;
}

/** What basket says about a sweep it closed: whether its 90 percent guard held the delisting back, and the run row's outcome. */
export interface CloseOutcome {
  status: number;
  closed?: { outcome: string; guarded: boolean; discontinued: number };
  error?: string;
}

/** Closes the sweep that began at `startedAt`: products it did not list are marked discontinued, if it covered enough of the shop. */
export async function completeSweep(origin: string, token: string, store: StoreId, seen: number, startedAt: string, fetchImpl: typeof fetch = fetch): Promise<CloseOutcome> {
  const { status, body } = await postJson(origin, '/api/ingest/catalog/complete', token, { store, seen, startedAt }, fetchImpl);
  const answer = (typeof body === 'object' && body !== null ? body : {}) as { outcome?: unknown; guarded?: unknown; discontinued?: unknown };
  if (status === 200 && typeof answer.outcome === 'string') {
    return { status, closed: { outcome: answer.outcome, guarded: answer.guarded === true, discontinued: typeof answer.discontinued === 'number' ? answer.discontinued : 0 } };
  }
  return { status, error: describe(body) ?? `HTTP ${status}` };
}

/** Tells basket the shop refused the sweep that began at `startedAt`, so its catalog row says "stalled" rather than saying nothing. */
export async function reportBlockedSweep(origin: string, token: string, store: StoreId, startedAt: string, reason: string, fetchImpl: typeof fetch = fetch): Promise<{ status: number; error?: string }> {
  const { status, body } = await postJson(origin, '/api/ingest/catalog/blocked', token, { store, startedAt, reason }, fetchImpl);
  return status === 200 ? { status } : { status, error: describe(body) ?? `HTTP ${status}` };
}

function isResults(body: unknown): body is { results: IngestItemResult[] } {
  return typeof body === 'object' && body !== null && Array.isArray((body as { results?: unknown }).results);
}

function describe(body: unknown): string | undefined {
  if (typeof body === 'object' && body !== null) {
    const { error, message } = body as { error?: unknown; message?: unknown };
    if (typeof error === 'string') {
      return typeof message === 'string' ? `${error}: ${message}` : error;
    }
  }
  return undefined;
}
