import {defineRouteScans} from '@lifekit-hq/tokens/screen';
import {expect, test} from '@playwright/test';

import {FROZEN_NOW, ROUTES} from './support/screens';

// The design judge and axe-core over every routed page: 390 and 1280 wide, light and dark. A finding
// is fixed in lifekit-common (a component, a token or a page template) and never accepted here, so
// this takes no `exceptions`.
defineRouteScans(
  {test, expect},
  {
    // Browse is the List with a drawer open, not a page of its own: the scan would read the library's drawer frame and the
    // dimmed List behind its scrim. It keeps its screen baseline in screens.spec.ts.
    routes: ROUTES.filter(route => route.name !== 'browse').map(route => ({
      name: route.name,
      url: route.path,
      prepare: async page => {
        await page.clock.install({time: FROZEN_NOW});
        await route.setup(page);
      },
      ready: async page => {
        await page.locator('cmn-page').first().waitFor();
        await route.reveal?.(page);
      },
    })),
  }
);
