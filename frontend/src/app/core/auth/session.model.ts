export type Role = 'owner' | 'member';

export interface SessionUser {
  readonly id: string;
  readonly displayName: string;
  /** The account's email, as the lifekit account holds it. */
  readonly email?: string | null;
  readonly role: Role;
}

export interface SessionResponse {
  readonly authenticated: boolean;
  readonly user: SessionUser | null;
}

/** The lifekit account's sign-out address, sent when the session came from it. */
export interface EndSession {
  readonly endSessionUrl: string;
}

export interface Member {
  readonly id: string;
  readonly displayName: string;
  readonly role: Role;
  readonly createdAt: string;
}

}
