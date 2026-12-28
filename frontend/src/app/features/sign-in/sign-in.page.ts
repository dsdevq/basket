import {ChangeDetectionStrategy, Component, inject, type OnInit, signal} from '@angular/core';
import {ActivatedRoute} from '@angular/router';
import {AlertComponent, ButtonComponent, PageComponent} from '@lifekit-hq/ui';

import {AUTH_PAGE_HOST, AuthIntroComponent} from '../../core/auth/auth-intro.component';
import {OidcSignIn} from '../../core/auth/oidc-sign-in';

/** What the sign-in page says when the server sent the person back with `?info=` or `?error=`. */
function bannerFor(
  info: string | null,
  error: string | null
): {kind: 'info' | 'error'; text: string} | null {
  if (error) {
    return {
      kind: 'error',
      text: 'Signing in with your lifekit account did not finish. Try again.',
    };
  }
  if (info === 'signed_out') {
    return {kind: 'info', text: 'You have signed out.'};
  }
  return null;
}

@Component({
  selector: 'bk-sign-in-page',
  imports: [AlertComponent, AuthIntroComponent, ButtonComponent, PageComponent],
  host: AUTH_PAGE_HOST,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <cmn-page title="basket" kind="list">
      <bk-auth-intro lead="The shopping list for the two of you" />
      @if (banner(); as banner) {
        <cmn-alert [title]="banner.text" [variant]="banner.kind" />
      }
      @if (forwarding()) {
        <p class="text-cmn-sm text-text-secondary" role="status">
          Taking you to your lifekit account…
        </p>
      } @else if (checking()) {
        <p class="text-cmn-sm text-text-secondary" role="status">One moment…</p>
      } @else {
        @if (oidcOn()) {
          <cmn-button (clicked)="continueWithLifekit()" variant="primary" icon="User">
            Sign in with your lifekit account
          </cmn-button>
        } @else {
          <p class="text-center text-cmn-xs text-text-secondary">
            Sign-in is not set up on this server yet.
          </p>
        }
      }
    </cmn-page>
  `,
})
export class SignInPage implements OnInit {
  private readonly oidc = inject(OidcSignIn);
  private readonly params = inject(ActivatedRoute).snapshot.queryParamMap;

  protected readonly banner = signal(bannerFor(this.params.get('info'), this.params.get('error')));
  protected readonly oidcOn = signal(false);
  protected readonly checking = signal(true);
  protected readonly forwarding = signal(false);

  public ngOnInit(): void {
    void this.decide();
  }

  private async decide(): Promise<void> {
    const state = await this.oidc.probe();
    this.oidcOn.set(state !== 'not-set-up');
    // A page reached with a message (signed out, a failed attempt) stays put; forwarding again would hide it and can loop.
    // Only a confirmed redirect forwards; an unknown answer keeps the button, so a rate limit or an outage does not strand the page.
    if (state === 'available' && this.banner() === null) {
      this.forwarding.set(true);
      this.oidc.start();
    }
    this.checking.set(false);
  }

  protected continueWithLifekit(): void {
    this.oidc.start();
  }
}
