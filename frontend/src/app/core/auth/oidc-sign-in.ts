import {inject, Injectable} from '@angular/core';

import {BrowserNavigation} from './browser-navigation';

const START_PATH = '/api/auth/oidc/start';
const NOT_FOUND = 404;

/**
 * `available`: the server redirects to the provider. `not-set-up`: the server answers 404, so the provider is off here.
 * `unknown`: anything else (no network, a rate limit, a server error), which says nothing about the provider.
 */
export type OidcState = 'available' | 'not-set-up' | 'unknown';

/** Sign-in through the lifekit account, the only way in: the server starts it and redirects to Logto, so the SPA only navigates. */
@Injectable({providedIn: 'root'})
export class OidcSignIn {
  private readonly navigation = inject(BrowserNavigation);

  /**
   * Asks the start address what the provider is. The redirect is not followed, so nothing leaves the page.
   */
  public async probe(): Promise<OidcState> {
    try {
      const response = await fetch(START_PATH, {redirect: 'manual', credentials: 'same-origin'});
      if (response.type === 'opaqueredirect') {
        return 'available';
      }
      return response.status === NOT_FOUND ? 'not-set-up' : 'unknown';
    } catch {
      return 'unknown';
    }
  }

  public start(returnUrl?: string): void {
    const query = returnUrl?.startsWith('/') ? `?returnUrl=${encodeURIComponent(returnUrl)}` : '';
    this.navigation.assign(START_PATH + query);
  }
}
