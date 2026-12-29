import type {ErrorReporterConfig} from '@lifekit-hq/core/monitoring';

/** The most the first paint waits for the reporter's address; past it the app starts without a reporter. */
const CONFIG_TIMEOUT_MS = 3000;

/**
 * Reads where this deployment reports browser errors from the server (`GET /api/errors/reporter`), since the Angular
 * build is one image for every deployment and holds no address of its own. Anything but a clean answer with a `dsn`
 * is "no reporter": reporting must never stop the app from starting.
 */
export async function loadReporterConfig(
  fetcher: typeof fetch = (input, init) => fetch(input, init)
): Promise<ErrorReporterConfig | null> {
  try {
    const response = await fetcher('/api/errors/reporter', {
      headers: {Accept: 'application/json'},
      signal: AbortSignal.timeout(CONFIG_TIMEOUT_MS),
    });
    if (!response.ok) {
      return null;
    }
    const body = (await response.json()) as Partial<
      Record<'dsn' | 'release' | 'environment', unknown>
    >;
    const text = (value: unknown): string | undefined =>
      typeof value === 'string' && value.trim() ? value.trim() : undefined;
    const dsn = text(body.dsn);
    return dsn ? {dsn, release: text(body.release), environment: text(body.environment)} : null;
  } catch {
    return null;
  }
}
