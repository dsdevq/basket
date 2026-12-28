import {HttpClient} from '@angular/common/http';
import {inject, Injectable} from '@angular/core';
import {firstValueFrom} from 'rxjs';

import type {EndSession, Member, SessionResponse} from './session.model';

/** The session and members endpoints of the API, one method each. */
@Injectable({providedIn: 'root'})
export class AuthApi {
  private readonly http = inject(HttpClient);

  public session(): Promise<SessionResponse> {
    return firstValueFrom(this.http.get<SessionResponse>('/api/session'));
  }

  /** Ends the basket session; the answer carries the lifekit account's end-session address when that session came from it. */
  public signOut(): Promise<EndSession | null> {
    return firstValueFrom(this.http.post<EndSession | null>('/api/auth/sign-out', {}));
  }

  public members(): Promise<Member[]> {
    return firstValueFrom(this.http.get<Member[]>('/api/members'));
  }
}
