import {ErrorHandler} from '@angular/core';
import {TestBed} from '@angular/core/testing';
import {provideErrorReporter} from '@lifekit-hq/core/monitoring';
import {close, flush} from '@sentry/angular';

import {CrashErrorHandler} from './crash-screen';
import {loadReporterConfig} from './error-reporter';

const answer =
  (body: unknown, status = 200) =>
  () =>
    Promise.resolve(new Response(JSON.stringify(body), {status}));

describe('loadReporterConfig', () => {
  it('returns the address, release and environment the server names', async () => {
    const config = await loadReporterConfig(
      answer({
        dsn: 'https://0123abcd@errors.example.ts.net:18898/3',
        release: '795ae0ad6384e753a17a24894b19272f0de6cb3e',
        environment: 'production',
      })
    );

    expect(config).toEqual({
      dsn: 'https://0123abcd@errors.example.ts.net:18898/3',
      release: '795ae0ad6384e753a17a24894b19272f0de6cb3e',
      environment: 'production',
    });
  });

  it('is no reporter when the server has no address', async () => {
    expect(
      await loadReporterConfig(answer({dsn: null, release: 'abc', environment: 'production'}))
    ).toBeNull();
  });

  it('is no reporter when the call fails or the server errors', async () => {
    expect(await loadReporterConfig(answer({}, 500))).toBeNull();
    expect(
      await loadReporterConfig(() => Promise.reject(new TypeError('Failed to fetch')))
    ).toBeNull();
  });
});

describe('an uncaught error through the app error handler', () => {
  afterEach(async () => {
    await close();
    vi.restoreAllMocks();
  });

  function boot(sent: string[]): void {
    const ingest = vi.fn((_url: RequestInfo | URL, init?: RequestInit) => {
      sent.push(typeof init?.body === 'string' ? init.body : '');
      return Promise.resolve(new Response('{}', {status: 200}));
    });
    TestBed.configureTestingModule({
      providers: [
        provideErrorReporter({
          dsn: 'https://0123abcd@errors.example.ts.net:18898/3',
          release: '795ae0ad6384e753a17a24894b19272f0de6cb3e',
          environment: 'production',
          fetch: ingest,
        }),
        {provide: ErrorHandler, useClass: CrashErrorHandler},
      ],
    });
  }

  it('reaches the tracker once, scrubbed, with the release', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const sent: string[] = [];
    boot(sent);

    TestBed.inject(ErrorHandler).handleError(
      new TypeError('cannot read list, card 4929123412341234, token=abc123secretvalue')
    );
    await flush(2000);

    expect(sent).toHaveLength(1);
    expect(sent[0]).toContain('"type":"TypeError"');
    expect(sent[0]).toContain('795ae0ad6384e753a17a24894b19272f0de6cb3e');
    expect(sent[0]).not.toContain('4929123412341234');
    expect(sent[0]).not.toContain('abc123secretvalue');
  });

  it('does not report a failed API call, which the backend reports itself', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const sent: string[] = [];
    boot(sent);

    TestBed.inject(ErrorHandler).handleError(
      Object.assign(new Error('Http failure'), {status: 500})
    );
    await flush(2000);

    expect(sent).toHaveLength(0);
  });
});
