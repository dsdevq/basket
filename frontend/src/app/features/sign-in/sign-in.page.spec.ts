import {TestBed} from '@angular/core/testing';
import {ActivatedRoute, convertToParamMap, provideRouter} from '@angular/router';

import {OidcSignIn, type OidcState} from '../../core/auth/oidc-sign-in';
import {SignInPage} from './sign-in.page';

async function setup(
  options: {probe?: OidcState; oidc?: boolean; query?: Record<string, string>} = {}
) {
  const probe: OidcState = options.probe ?? (options.oidc ? 'available' : 'not-set-up');
  const oidc = {probe: vi.fn().mockResolvedValue(probe), start: vi.fn()};
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      {provide: OidcSignIn, useValue: oidc},
      {
        provide: ActivatedRoute,
        useValue: {snapshot: {queryParamMap: convertToParamMap(options.query ?? {})}},
      },
    ],
  });
  const fixture = TestBed.createComponent(SignInPage);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  const host = fixture.nativeElement as HTMLElement;
  const lifekitButton = () =>
    [...host.querySelectorAll('cmn-button button')].find(b =>
      /lifekit account/.test(b.textContent ?? '')
    ) as HTMLButtonElement | undefined;
  return {fixture, host, lifekitButton, oidc};
}

describe('SignInPage', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('forwards to the lifekit sign-in on its own when that is on', async () => {
    const {oidc, host} = await setup({oidc: true});

    expect(oidc.start).toHaveBeenCalledOnce();
    expect(host.querySelector('cmn-app-mark')).not.toBeNull();
  });

  it('stays put, with the message, after signing out', async () => {
    const {oidc, host, lifekitButton} = await setup({oidc: true, query: {info: 'signed_out'}});

    expect(oidc.start).not.toHaveBeenCalled();
    expect(host.textContent).toContain('You have signed out');
    lifekitButton()?.click();
    expect(oidc.start).toHaveBeenCalledOnce();
  });

  it('stays put, with the message, after a failed attempt', async () => {
    const {oidc, host} = await setup({oidc: true, query: {error: 'OIDC_FAILED'}});

    expect(oidc.start).not.toHaveBeenCalled();
    expect(host.textContent).toContain('did not finish');
  });

  it('keeps the lifekit button and does not forward when the probe cannot tell, so an outage cannot strand the page', async () => {
    const {oidc, lifekitButton} = await setup({probe: 'unknown'});

    expect(oidc.start).not.toHaveBeenCalled();
    expect(lifekitButton()).toBeDefined();
  });

  it('says sign-in is not set up, with no button, when the lifekit sign-in is off', async () => {
    const {oidc, host, lifekitButton} = await setup({oidc: false});

    expect(oidc.start).not.toHaveBeenCalled();
    expect(lifekitButton()).toBeUndefined();
    expect(host.textContent).toContain('Sign-in is not set up on this server yet.');
  });
});
