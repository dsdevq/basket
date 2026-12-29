import {HttpClient} from '@angular/common/http';
import {inject, Injectable} from '@angular/core';
import {firstValueFrom} from 'rxjs';

import type {StoreId} from '../prices/prices.model';
import type {Guess, ListItem, Reading} from './list.model';

/**
 * Edits skip the service worker: with no signal it answers 504 for them, and the list tells "no signal" (status 0, so the
 * edit is queued and replayed) from a server that refused. ngsw-bypass lets the browser's own failure through.
 */
const DIRECT = {headers: {'ngsw-bypass': 'true'}};

@Injectable({providedIn: 'root'})
export class ListApi {
  private readonly http = inject(HttpClient);

  public async items(): Promise<ListItem[]> {
    const response = await firstValueFrom(this.http.get<{items: ListItem[]}>('/api/list'));
    return response.items;
  }

  public add(text: string): Promise<ListItem> {
    return firstValueFrom(this.http.post<ListItem>('/api/list/items', {text}, DIRECT));
  }

  /** Adds a product picked on the Shelf; the server answers with the open line when it is already there. */
  public addProduct(productId: string, store: StoreId | null): Promise<ListItem> {
    return firstValueFrom(this.http.post<ListItem>('/api/list/items', {productId, store}, DIRECT));
  }

  /** Links a typed line to a product; with `remember` the line's words are kept as another name of the product. */
  public linkProduct(id: string, productId: string, remember: boolean): Promise<ListItem> {
    return firstValueFrom(
      this.http.put<ListItem>(`/api/list/items/${id}/product`, {productId, remember})
    );
  }

  /** What basket reads in the words being typed; the server applies the household's enabled language packs. */
  public read(text: string): Promise<Reading> {
    return firstValueFrom(this.http.get<Reading>('/api/list/interpret', {params: {text}}));
  }

  /** Whether this basket has a Guess provider: without one the button is hidden. */
  public async guessAvailable(): Promise<boolean> {
    const status = await firstValueFrom(this.http.get<{available: boolean}>('/api/list/guess'));
    return status.available;
  }

  /** Asks the provider which catalogue products a typed line means; one request, answered in about ten seconds. */
  public guess(id: string): Promise<Guess> {
    return firstValueFrom(this.http.post<Guess>(`/api/list/items/${id}/guess`, {}));
  }

  /** "No": these words are not that product, and the List does not ask again. */
  public rejectSuggestion(text: string, productId: string): Promise<void> {
    return firstValueFrom(this.http.post<void>('/api/alias-proposals/reject', {text, productId}));
  }

  public setChecked(id: string, checked: boolean): Promise<ListItem> {
    return firstValueFrom(this.http.patch<ListItem>(`/api/list/items/${id}`, {checked}, DIRECT));
  }

  /** Changes the shop a ticked item was bought at, when it was not the one recorded at the tick. */
  public setBoughtAt(id: string, store: StoreId): Promise<ListItem> {
    return firstValueFrom(
      this.http.patch<ListItem>(`/api/list/items/${id}/bought-at`, {store}, DIRECT)
    );
  }

  /** Sets how many packs a line is and its note; both are replaced, null clears one. */
  public setDetails(id: string, quantity: number | null, note: string | null): Promise<ListItem> {
    return firstValueFrom(
      this.http.patch<ListItem>(`/api/list/items/${id}/details`, {quantity, note}, DIRECT)
    );
  }

  /**
   * Marks a line unavailable on this trip, keeping it on the list; `store` is the shop it was not at, or null to let the server
   * take the line's pick, else the plan's shop. Marking a marked line again changes only its shop.
   */
  public markUnavailable(id: string, store: StoreId | null): Promise<ListItem> {
    return firstValueFrom(
      this.http.put<ListItem>(`/api/list/items/${id}/unavailable`, {store}, DIRECT)
    );
  }

  /** Puts an unavailable line back with what is still to buy. */
  public clearUnavailable(id: string): Promise<ListItem> {
    return firstValueFrom(this.http.delete<ListItem>(`/api/list/items/${id}/unavailable`, DIRECT));
  }

  /** Files the ticked items, and the lines marked unavailable, as a trip in the history and takes the ticked ones off the list. */
  public close(): Promise<unknown> {
    return firstValueFrom(this.http.post('/api/list/close', {}, DIRECT));
  }

  public remove(id: string): Promise<void> {
    return firstValueFrom(this.http.delete<void>(`/api/list/items/${id}`, DIRECT));
  }
}
