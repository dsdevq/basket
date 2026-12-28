import {HttpClient} from '@angular/common/http';
import {inject, Injectable} from '@angular/core';
import {firstValueFrom} from 'rxjs';

export interface LanguagePack {
  readonly id: string;
  readonly name: string;
  readonly enabled: boolean;
}

export interface HouseholdSettings {
  readonly region: string;
  readonly regionName: string;
  readonly packs: readonly LanguagePack[];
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
}
