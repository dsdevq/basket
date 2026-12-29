import {DOCUMENT} from '@angular/common';
import {inject, Injectable} from '@angular/core';

/**
 * Keeps the screen awake while shop mode is open, where the browser has the Wake Lock API. The browser releases the lock
 * whenever the page is hidden, so it is asked for again when the page shows once more. Where the API is missing, or the
 * request is refused (low battery), the screen simply times out as it always did.
 */
@Injectable({providedIn: 'root'})
export class WakeLockService {
  private readonly document = inject(DOCUMENT);
  private sentinel: WakeLockSentinel | null = null;
  private wanted = false;
  private readonly onVisible = (): void => {
    if (this.wanted && this.document.visibilityState === 'visible') {
      void this.request();
    }
  };

  public async hold(): Promise<void> {
    this.wanted = true;
    this.document.addEventListener('visibilitychange', this.onVisible);
    await this.request();
  }

  public async release(): Promise<void> {
    this.wanted = false;
    this.document.removeEventListener('visibilitychange', this.onVisible);
    const held = this.sentinel;
    this.sentinel = null;
    await held?.release().catch(() => undefined);
  }

  private async request(): Promise<void> {
    const wakeLock = this.document.defaultView?.navigator.wakeLock;
    if (!wakeLock || this.sentinel) {
      return;
    }
    try {
      const sentinel = await wakeLock.request('screen');
      if (!this.wanted) {
        // Shop mode closed while the request was out.
        await sentinel.release();
        return;
      }
      sentinel.addEventListener('release', () => {
        if (this.sentinel === sentinel) {
          this.sentinel = null;
        }
      });
      this.sentinel = sentinel;
    } catch {
      // Refused: nothing to keep awake.
    }
  }
}
