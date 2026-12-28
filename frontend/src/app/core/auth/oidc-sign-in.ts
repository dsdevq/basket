import {inject, Injectable} from '@angular/core';

import {BrowserNavigation} from './browser-navigation';

const START_PATH = '/api/auth/oidc/start';

/** Sign-in through the lifekit account, the only way in: the server starts it and redirects to Logto, so the SPA only navigates. */
@Injectable({providedIn: 'root'})
export class OidcSignIn {
  private readonly navigation = inject(BrowserNavigation);

  /**
   * Whether the lifekit account sign-in is on here. The server answers the start address with a redirect when it is
   * and with 404 when it is not configured; the redirect is not followed, so nothing leaves the page.
   */
  public async isAvailable(): Promise<boolean> {
    try {
      const response = await fetch(START_PATH, {redirect: 'manual', credentials: 'same-origin'});
      return response.type === 'opaqueredirect';
    } catch {
      return false;
    }
  }

  public start(returnUrl?: string): void {
    const query = returnUrl?.startsWith('/') ? `?returnUrl=${encodeURIComponent(returnUrl)}` : '';
    this.navigation.assign(START_PATH + query);
  }
}
