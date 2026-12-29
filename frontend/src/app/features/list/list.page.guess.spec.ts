import {TestBed} from '@angular/core/testing';
import {of} from 'rxjs';

import {setRegion} from '../../core/region/region';
import {IRELAND} from '../../core/region/region.fixture';
import {GuessSheetComponent} from './guess.sheet';
import type {ListItem} from './list.model';
import {item, product, render, settle, typeText} from './list.page.harness';

describe('ListPage Guess', () => {
  beforeEach(() => setRegion(IRELAND));

  afterEach(() => {
    TestBed.resetTestingModule();
  });

  describe('Guess', () => {
    const shelf = product('milk', 'Whole Milk');
    const nothingRead = {text: 'zorbel', quantity: null, note: null, matches: []};

    it('is hidden when the basket has no provider', async () => {
      const h = await render([item('1', 'zorbel')], [], [shelf]);
      h.api.read.mockResolvedValue(nothingRead);
      await typeText(h, 'zorbel');

      expect(h.host.querySelector('button[aria-label="Guess the product for zorbel"]')).toBeNull();
      expect(h.host.querySelector('[data-testid="offer-guess"]')).toBeNull();
    });

    it('shows Guess on an unlinked line and opens the sheet for it', async () => {
      const h = await render([item('1', 'zorbel')], [], [shelf], [], true);
      h.drawer.open.mockReturnValue({afterClosed: () => of(false)});

      h.host
        .querySelector<HTMLButtonElement>('button[aria-label="Guess the product for zorbel"]')
        ?.click();
      await settle(h.fixture);

      const [component, config] = h.drawer.open.mock.calls[0] as [
        unknown,
        {data: {item: ListItem}},
      ];
      expect(component).toBe(GuessSheetComponent);
      expect(config.data.item.id).toBe('1');
    });

    it('does not show Guess on a linked line or a ticked one', async () => {
      const h = await render(
        [item('1', 'Whole Milk', {productId: 'milk'}), item('2', 'zorbel', {checked: true})],
        [],
        [shelf],
        [],
        true
      );

      expect(h.host.querySelector('button[aria-label^="Guess the product for"]')).toBeNull();
    });

    it('offers Add and guess in the add bar when nothing on the Shelf fits, and guesses the new line', async () => {
      const h = await render([], [], [shelf], [], true);
      h.api.read.mockResolvedValue(nothingRead);
      h.api.add.mockResolvedValue(item('9', 'zorbel'));
      h.drawer.open.mockReturnValue({afterClosed: () => of(false)});

      await typeText(h, 'zorbel');
      await vi.waitFor(() => {
        h.fixture.detectChanges();
        expect(h.host.querySelector('[data-testid="offer-guess"]')).not.toBeNull();
      });
      h.host.querySelector<HTMLButtonElement>('[data-testid="offer-guess"] button')?.click();
      await settle(h.fixture);

      expect(h.api.add).toHaveBeenCalledWith('zorbel');
      const config = h.drawer.open.mock.calls[0]?.[1] as {data: {item: ListItem}};
      expect(config.data.item.id).toBe('9');
    });
  });
});
