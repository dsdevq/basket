// Serves the production build the way the API does: static files, the Content-Security-Policy from appsettings.json
// (so a spec runs the bundle under the policy it ships with), and index.html for every unknown path.
import {readFileSync, statSync} from 'node:fs';
import {createServer} from 'node:http';
import {extname, join, normalize} from 'node:path';

const root = join(import.meta.dirname, '..', 'dist', 'basket', 'browser');
const settings = join(
  import.meta.dirname,
  '..',
  '..',
  'backend',
  'src',
  'Basket.Api',
  'appsettings.json'
);
const csp = JSON.parse(readFileSync(settings, 'utf8')).Security.ContentSecurityPolicy;
const port = Number(process.env.PORT ?? 4301);
const types = {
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

function fileFor(pathname) {
  const file = join(root, normalize(decodeURIComponent(pathname)));
  try {
    return file.startsWith(root) && statSync(file).isFile() ? file : join(root, 'index.html');
  } catch {
    return join(root, 'index.html');
  }
}

// What GET /api/region answers for Ireland, the default region: the app reads its currency, zone and shop names from it.
const region = {
  id: 'ie',
  name: 'Ireland',
  timeZone: 'Europe/Dublin',
  culture: 'en-IE',
  currencyCode: 'EUR',
  currencySymbol: '€',
  mainShop: 'lidl',
  secondShop: 'aldi',
  shops: [
    {
      slug: 'lidl',
      name: 'Lidl',
      loyaltyScheme: 'Lidl Plus',
      urlExample: 'https://www.lidl.ie/p/aubergine/p11214436',
      roles: ['reader', 'card', 'receipts'],
      cardFormat: 'qr',
      cardHint: 'The text behind the QR code in the Lidl Plus app',
    },
    {
      slug: 'aldi',
      name: 'Aldi',
      loyaltyScheme: '',
      urlExample: 'https://www.aldi.ie/product/clonbawn-protein-milk-000000000000422541',
      roles: ['reader', 'receipts'],
      cardFormat: 'code128',
      cardHint: 'The number on the card',
    },
    {
      slug: 'tesco',
      name: 'Tesco',
      loyaltyScheme: 'Clubcard',
      urlExample: '',
      roles: ['card', 'receipts'],
      cardFormat: 'code128',
      cardHint: 'The Clubcard number',
    },
    {
      slug: 'dunnes',
      name: 'Dunnes',
      loyaltyScheme: 'Value Club',
      urlExample: '',
      roles: ['card', 'receipts'],
      cardFormat: 'code128',
      cardHint: 'The Value Club card number',
    },
    {
      slug: 'centra',
      name: 'Centra',
      loyaltyScheme: 'My Centra',
      urlExample: '',
      roles: ['card', 'receipts'],
      cardFormat: 'code128',
      cardHint: 'The My Centra card number',
    },
    {
      slug: 'polonez',
      name: 'Polonez',
      loyaltyScheme: 'SAVE Club',
      urlExample: '',
      roles: ['card', 'receipts'],
      cardFormat: 'code128',
      cardHint: 'The SAVE Club card number',
    },
  ],
};

createServer((req, res) => {
  const pathname = new URL(req.url, 'http://x').pathname;
  if (pathname === '/api/region') {
    res.writeHead(200, {'content-type': 'application/json'});
    res.end(JSON.stringify(region));
    return;
  }
  const file = fileFor(pathname);
  res.writeHead(200, {
    'content-type': types[extname(file)] ?? 'application/octet-stream',
    'content-security-policy': csp,
  });
  res.end(readFileSync(file));
}).listen(port, '127.0.0.1');
