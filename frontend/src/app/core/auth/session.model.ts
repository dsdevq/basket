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

/** A credential for the PC-side price reader. The raw token is never listed; only its label and date. */
export interface IngestToken {
  readonly id: string;
  readonly label: string | null;
  readonly createdAt: string;
}

/** The one answer that carries the raw token: shown once, then only its hash exists. */
export interface CreatedIngestToken {
  readonly id: string;
  readonly label: string | null;
  readonly createdAt: string;
  readonly token: string;
}
