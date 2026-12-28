import {computed, inject} from '@angular/core';
import {patchState, signalStore, withComputed, withMethods, withState} from '@ngrx/signals';

import {describeFailure, statusOf} from '../http-status';
import {offlineCache} from '../offline/offline-cache';
import {AuthApi} from './auth.api';
import type {SessionUser} from './session.model';

interface SessionState {
  readonly loaded: boolean;
  readonly user: SessionUser | null;
  /** Why the last `/api/session` call failed, or null when it did not. A failure is not "signed out". */
  readonly loadFailure: string | null;
}

/** Who is signed in. Loaded once from `/api/session`; the lifekit sign-in sets it through a refresh. */
export const SessionStore = signalStore(
  {providedIn: 'root'},
  withState<SessionState>({loaded: false, user: null, loadFailure: null}),
  withComputed(({user}) => ({
    isSignedIn: computed(() => user() !== null),
    isOwner: computed(() => user()?.role === 'owner'),
  })),
  withMethods((store, api = inject(AuthApi)) => {
    /** Keeps the signed-in person for an offline start; drops everything when nobody is signed in. */
    const remember = (user: SessionUser | null): void => {
      if (user) {
        offlineCache.writeSession(user);
      } else {
        offlineCache.forget();
      }
    };
    return {
      /**
       * Resolves once the first answer is in. When the server cannot be reached (or answers with an error) the
       * store stays unloaded and says why in `loadFailure`, so the next call asks again.
       */
      async ensureLoaded(): Promise<void> {
        if (store.loaded()) {
          return;
        }
        try {
          const session = await api.session();
          remember(session.user);
          patchState(store, {loaded: true, user: session.user, loadFailure: null});
        } catch (error) {
          // No answer at all (no signal): open as the person last seen on this phone, so the list can show what it
          // remembers. An answer with an error status is not "offline" and keeps the unreachable page.
          const remembered = statusOf(error) === 0 ? offlineCache.readSession<SessionUser>() : null;
          if (remembered) {
            patchState(store, {loaded: true, user: remembered, loadFailure: null});
            return;
          }
          patchState(store, {loaded: false, user: null, loadFailure: describeFailure(error)});
        }
      },
      async refresh(): Promise<void> {
        const session = await api.session();
        remember(session.user);
        patchState(store, {loaded: true, user: session.user, loadFailure: null});
      },
      setUser(user: SessionUser | null): void {
        remember(user);
        patchState(store, {loaded: true, user, loadFailure: null});
      },
      /** Ends the session and clears the store. Returns the lifekit account's end-session address to leave for, if any. */
      async signOut(): Promise<string | null> {
        try {
          const ended = await api.signOut();
          return ended?.endSessionUrl ?? null;
        } finally {
          remember(null);
          patchState(store, {user: null});
        }
      },
    };
  })
);
