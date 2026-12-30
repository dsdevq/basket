import {createHash} from 'node:crypto';
import {cpSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync} from 'node:fs';
import {createServer, type Server} from 'node:http';
import type {AddressInfo} from 'node:net';
import {tmpdir} from 'node:os';
import {extname, join, normalize} from 'node:path';

import {expect, type Page, test} from '@playwright/test';

// The service worker is the one thing every other spec blocks (`serviceWorkers: 'block'`, so page.route can answer the API). Here
// it runs for real, against a copy of the production build served by a server of its own that answers `/api`, because a
// page controlled by the worker no longer goes through page.route.
test.use({serviceWorkers: 'allow'});
// Each test waits for a real registration and a full install of the shell (`installed`), which a loaded machine
// stretches past the default 30 s; every wait ends as soon as the worker reports the state it waits for.
test.describe.configure({timeout: 90_000});

const DIST = join(__dirname, '..', 'dist', 'basket', 'browser');
const SETTINGS = join(__dirname, '..', '..', 'backend', 'src', 'Basket.Api', 'appsettings.json');
const CSP = JSON.parse(readFileSync(SETTINGS, 'utf8')).Security.ContentSecurityPolicy as string;
const TYPES: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json',
  '.webmanifest': 'application/manifest+json',
  '.png': 'image/png',
  '.svg': 'image/svg+xml',
  '.ico': 'image/x-icon',
  '.woff2': 'font/woff2',
};
const OWNER = {authenticated: true, user: {id: 'u1', displayName: 'Anna', role: 'owner'}};
const GUEST = {authenticated: false, user: null};
const ITEM = {
  id: 'item-1',
  text: 'Milk',
  checked: false,
  addedAt: '2026-11-03T09:00:00Z',
  addedBy: {id: 'u1', name: 'Anna'},
  checkedAt: null,
  checkedBy: null,
};

let root: string;
let server: Server;
let origin: string;
let signedIn = false;
const apiHits: string[] = [];

function serve(pathname: string): {file: string; status: number} {
  const file = join(root, normalize(decodeURIComponent(pathname)));
  try {
    if (file.startsWith(root) && statSync(file).isFile()) {
      return {file, status: 200};
    }
  } catch {
    // Not a file: an app route, answered with the shell.
  }
  return {file: join(root, 'index.html'), status: 200};
}

test.beforeAll(async () => {
  root = mkdtempSync(join(tmpdir(), 'basket-sw-'));
  cpSync(DIST, root, {recursive: true});
  server = createServer((req, res) => {
    const {pathname} = new URL(req.url ?? '/', 'http://x');
    if (pathname.startsWith('/api/')) {
      apiHits.push(pathname);
      res.writeHead(200, {'content-type': 'application/json', 'cache-control': 'no-store'});
      res.end(
        JSON.stringify(
          pathname === '/api/session' ? (signedIn ? OWNER : GUEST) : {items: [ITEM], members: []}
        )
      );
      return;
    }
    const {file, status} = serve(pathname);
    res.writeHead(status, {
      'content-type': TYPES[extname(file)] ?? 'application/octet-stream',
      'content-security-policy': CSP,
      // As the API serves them: hashed bundles are immutable, the shell and the worker are re-checked.
      'cache-control': /-[A-Za-z0-9]{8}\.(js|css|woff2)$/.test(file)
        ? 'public, max-age=31536000, immutable'
        : 'no-cache',
    });
    res.end(readFileSync(file));
  });
  await new Promise<void>(resolve => server.listen(0, '127.0.0.1', resolve));
  origin = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
});

test.afterAll(async () => {
  await new Promise(resolve => server.close(resolve));
  rmSync(root, {recursive: true, force: true});
});

test.beforeEach(() => {
  signedIn = false;
  apiHits.length = 0;
});

interface Manifest {
  timestamp: number;
  assetGroups: {installMode: string; urls: string[]}[];
}

/** A release as the worker knows it: its manifest's hash and the shell files it downloads before serving it. */
interface Release {
  hash: string;
  shell: string[];
}

function manifestFile(): string {
  return join(root, 'ngsw.json');
}

/** The worker names a release by the SHA-1 of its manifest's JSON, the hash `/ngsw/state` reports. */
function release(manifest: Manifest): Release {
  return {
    hash: createHash('sha1').update(JSON.stringify(manifest)).digest('hex'),
    shell: manifest.assetGroups
      .filter(group => group.installMode === 'prefetch')
      .flatMap(group => group.urls),
  };
}

function served(): {manifest: Manifest; release: Release} {
  const manifest = JSON.parse(readFileSync(manifestFile(), 'utf8')) as Manifest;
  return {manifest, release: release(manifest)};
}

/** Puts a new release on the server, as a deploy does: a new ngsw.json. */
function publish(manifest: Manifest): Release {
  writeFileSync(manifestFile(), JSON.stringify(manifest));
  return release(manifest);
}

/**
 * The worker's own account of itself, read from the page: whether it controls the page, the state and latest release
 * its `/ngsw/state` page reports, and which shell files of that release it has not stored yet.
 */
async function workerState(
  page: Page,
  shell: string[]
): Promise<{controlled: boolean; driver: string | null; latest: string | null; missing: string[]}> {
  return page.evaluate(async files => {
    const controlled = navigator.serviceWorker.controller !== null;
    // Only the worker answers /ngsw/state; this server answers an unknown path with the shell.
    const state = controlled ? await (await fetch('/ngsw/state')).text() : '';
    const stored = new Set<string>();
    for (const name of await caches.keys()) {
      if (/:assets:[^:]+:cache$/.test(name)) {
        for (const request of await (await caches.open(name)).keys()) {
          stored.add(new URL(request.url).pathname);
        }
      }
    }
    return {
      controlled,
      driver: /^Driver state: (\S+)/m.exec(state)?.[1] ?? null,
      latest: /^Latest manifest hash: (\S+)/m.exec(state)?.[1] ?? null,
      missing: files.filter(file => !stored.has(file)),
    };
  }, shell);
}

/**
 * Resolves once the worker controls the page, is running normally, takes `current` as its latest release and has
 * stored every shell file of it. `expect.poll` awaits each reading; `page.waitForFunction` takes the Promise an async
 * predicate returns as truthy and returns at once. Registration waits for the app to settle (up to 30 s,
 * REGISTRATION_DELAY_MS) and the first install downloads the whole shell, hence the 45 s.
 */
async function installed(page: Page, current: Release): Promise<void> {
  await expect
    .poll(() => workerState(page, current.shell), {timeout: 45_000})
    .toEqual({controlled: true, driver: 'NORMAL', latest: current.hash, missing: []});
}

test('serves the app shell with no network, and never keeps an API answer', async ({
  page,
  context,
}) => {
  await page.goto(`${origin}/sign-in`);
  await expect(page.locator('cmn-page')).toBeVisible();
  await installed(page, served().release);

  await context.setOffline(true);
  await page.reload();

  // The shell came from the worker's cache; the session call had nowhere to go, so the app says so
  // instead of showing a stale session.
  await expect(page.getByRole('heading', {name: 'Cannot reach basket'})).toBeVisible();
  await expect(page.locator('lk-offline-banner')).toHaveCount(0);

  const cached = await page.evaluate(async () => {
    const urls: string[] = [];
    for (const name of await caches.keys()) {
      for (const request of await (await caches.open(name)).keys()) {
        urls.push(new URL(request.url).pathname);
      }
    }
    return urls;
  });
  expect(cached).toContain('/index.html');
  expect(cached.filter(url => url.startsWith('/api'))).toEqual([]);
});

test('offers the new version once it is downloaded, and runs it on Reload', async ({page}) => {
  const {manifest, release: current} = served();
  await page.goto(`${origin}/sign-in`);
  await installed(page, current);

  // A returning visit: the worker answers this navigation, so the page runs the installed release. The new release goes
  // on the server only after that; published earlier, the worker's own update checks (on navigation and when idle)
  // could take it before the page runs the old one, and there would be nothing to offer.
  signedIn = true;
  await page.goto(`${origin}/list`);
  await expect(page.locator('cmn-page').first()).toBeVisible();
  await installed(page, current);

  // Changing the timestamp changes the manifest hash the worker compares.
  const next = publish({...manifest, timestamp: manifest.timestamp + 1});
  // The worker also checks on navigation, after an idle delay; coming back to the app is the quicker trigger.
  await page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')));
  const prompt = page.locator('lk-update-prompt');
  await expect(prompt.getByRole('button', {name: /reload/i})).toBeVisible({timeout: 30_000});

  await Promise.all([
    page.waitForNavigation(),
    prompt.getByRole('button', {name: /reload/i}).click(),
  ]);
  await expect(page.locator('cmn-page').first()).toBeVisible();
  await expect(prompt.getByRole('button', {name: /reload/i})).toHaveCount(0);
  // The worker gives a new page its latest release, which is now the new one.
  await installed(page, next);
});
