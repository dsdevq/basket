import type {Region} from './region';

/** What `GET /api/region` answers for Ireland, the default region (the backend's `Ireland.Region`). */
export const IRELAND: Region = {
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
    },
    {
      slug: 'aldi',
      name: 'Aldi',
      loyaltyScheme: '',
      urlExample: 'https://www.aldi.ie/product/clonbawn-protein-milk-000000000000422541',
    },
  ],
};
