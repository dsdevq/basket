import {type ErrorReporterConfig, scrubData, scrubEvent} from '@lifekit-hq/core/monitoring';
import {init as initSentry, makeFetchTransport} from '@sentry/angular';

/** The most the reporter waits for its address; past it the app runs without a reporter. */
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

/**
 * Starts the browser reporter once its address is known, after the app has begun to start: the address is fetched
 * from the server, and holding the bootstrap for that call delays the service worker's update check enough to
 * break it. The options are lifekit-common's `provideErrorReporter` ones (no user, cookies, headers, bodies, query
 * strings, sessions or traces; every event through `scrubEvent`), as that provider can only be set up before bootstrap.
 */
export function startErrorReporter(config: ErrorReporterConfig | null): void {
  const dsn = config?.dsn?.trim();
  if (!config || !dsn) {
    return;
  }
  initSentry({
    dsn,
    release: config.release,
    environment: config.environment,
    ...(config.fetch ? {transport: options => makeFetchTransport(options, config.fetch)} : {}),
    dataCollection: {
      userInfo: false,
      cookies: false,
      httpHeaders: false,
      httpBodies: [],
      urlQueryParams: false,
    },
    tracesSampleRate: 0,
    integrations: defaults => defaults.filter(integration => integration.name !== 'BrowserSession'),
    beforeSend: scrubEvent,
    beforeBreadcrumb: crumb =>
      crumb.category === 'ui.input'
        ? null
        : {...crumb, ...(crumb.data ? {data: scrubData(crumb.data)} : {})},
  });
}
