import {HttpClient, HttpParams} from '@angular/common/http';
import {inject, Injectable} from '@angular/core';
import {firstValueFrom} from 'rxjs';

import type {StoreId} from '../prices/prices.model';
import type {Trip} from './history.model';
import type {ReceiptRead, ReceiptReaders, ReceiptSave} from './receipt.model';

@Injectable({providedIn: 'root'})
export class ReceiptsApi {
  private readonly http = inject(HttpClient);

  public readers(): Promise<ReceiptReaders> {
    return firstValueFrom(this.http.get<ReceiptReaders>('/api/receipts/readers'));
  }

  /** Sends the photo as the request body; the answer is what was read, and nothing is saved. */
  public read(shop: StoreId, reader: string, photo: Blob): Promise<ReceiptRead> {
    const params = new HttpParams().set('shop', shop).set('reader', reader);
    return firstValueFrom(
      this.http.post<ReceiptRead>('/api/receipts/read', photo, {
        params,
        headers: {'Content-Type': photo.type},
      })
    );
  }

  public save(receipt: ReceiptSave): Promise<Trip> {
    return firstValueFrom(this.http.post<Trip>('/api/receipts', receipt));
  }
}
