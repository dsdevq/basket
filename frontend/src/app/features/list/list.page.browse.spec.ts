import {TestBed} from '@angular/core/testing';

import {setRegion} from '../../core/region/region';
import {IRELAND} from '../../core/region/region.fixture';
import {BrowseSheetComponent} from '../shelf/browse.sheet';
import {render, settle} from './list.page.harness';

// BASK-91: the List's add bar opens Browse, a bottom sheet on a phone and a side panel on a PC.
describe('ListPage Browse', () => {
  beforeEach(() => setRegion(IRELAND));

  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('opens Browse, a sheet on a phone and a side panel on a PC, from the button in the add bar, and adds nothing', async () => {
    const h = await render([], [], []);

    h.host.querySelector<HTMLButtonElement>('button[aria-label="Browse products"]')?.click();
    await settle(h.fixture);

    const [component, config] = h.drawer.open.mock.calls[0] as [
      unknown,
      {title: string; mode: string},
    ];
    expect(component).toBe(BrowseSheetComponent);
    expect(config).toMatchObject({title: 'Browse', mode: 'responsive'});
    expect(h.api.add).not.toHaveBeenCalled();
  });
});
