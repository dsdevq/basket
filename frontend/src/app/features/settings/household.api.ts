import {HttpClient} from '@angular/common/http';
import {inject, Injectable} from '@angular/core';
import {firstValueFrom} from 'rxjs';

export interface LanguagePack {
  readonly id: string;
  readonly name: string;
  readonly enabled: boolean;
}

export interface ShopSetting {
  readonly slug: string;
  readonly name: string;
  readonly enabled: boolean;
}

export interface HouseholdSettings {
  readonly packs: readonly LanguagePack[];
  readonly shops: readonly ShopSetting[];
}

@Injectable({providedIn: 'root'})
export class HouseholdApi {
  private readonly http = inject(HttpClient);

  public read(): Promise<HouseholdSettings> {
    return firstValueFrom(this.http.get<HouseholdSettings>('/api/household-settings'));
  }

  /** Turns exactly these language packs on. */
  public setPacks(packs: readonly string[]): Promise<HouseholdSettings> {
    return firstValueFrom(this.http.put<HouseholdSettings>('/api/household-settings', {packs}));
  }

  /** Turns exactly these shops on; the lists, cards and pickers show only them. */
  public setShops(shops: readonly string[]): Promise<HouseholdSettings> {
    return firstValueFrom(this.http.put<HouseholdSettings>('/api/household-settings', {shops}));
  }
}
