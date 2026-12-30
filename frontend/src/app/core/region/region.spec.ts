import {activeRegion, culture, loadRegion, setRegion, shopName, shownShops} from './region';
import {IRELAND} from './region.fixture';

/** The region plugin: the one source of the frontend's time zone, culture, currency and shop names (docs/decisions.md, "Region"). */
describe('region', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('names the reader shops of the region, main shop first', () => {
    expect(shownShops()).toEqual(
      IRELAND.shops.filter(shop => shop.roles.includes('reader')).map(shop => shop.slug)
    );
    expect(shopName(IRELAND.mainShop)).toBe(IRELAND.shops[0].name);
  });

  it('names a shop the region no longer lists by its slug', () => {
    expect(shopName('spar')).toBe('Spar');
  });

  it('uses the browser culture and no shops until a region is read', () => {
    setRegion({...IRELAND, culture: '', shops: []});

    expect(culture()).toBeUndefined();
    expect(shownShops()).toEqual([]);
  });

  it('reads the region from the server and keeps it for an offline start', async () => {
    const other = {...IRELAND, id: 'xx', currencySymbol: '$'};
    vi.stubGlobal('fetch', () => Promise.resolve(Response.json(other)));
    await loadRegion();
    expect(activeRegion().currencySymbol).toBe('$');

    setRegion({...IRELAND, currencySymbol: ''});
    vi.stubGlobal('fetch', () => Promise.reject(new Error('offline')));
    await loadRegion();
    expect(activeRegion().id).toBe('xx');
  });

  it('keeps the last region when the server refuses, as it does a signed-out visit', async () => {
    setRegion(IRELAND);
    vi.stubGlobal('fetch', () => Promise.resolve(new Response('', {status: 401})));

    await loadRegion();

    expect(activeRegion()).toEqual(IRELAND);
  });
});
