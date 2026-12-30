import type {StoreId} from '../prices/prices.model';

/** A way to read a receipt photo; `GET /api/receipts/readers` lists none when the install has no key. */
export interface ReceiptReader {
  readonly id: string;
  readonly name: string;
}

export interface ReceiptReaders {
  readonly readers: readonly ReceiptReader[];
}

/** A shop the region says takes receipts (`roles` has `receipts`) and the household has on. */
export interface ReceiptShop {
  readonly slug: StoreId;
  readonly name: string;
}

/** What the receipt sheet is opened with. */
export interface ReceiptSheetData extends ReceiptReaders {
  readonly shops: readonly ReceiptShop[];
}

/** One line as read or as the person corrected it. `quantity` is a count, or kilograms for a weighed line. */
export interface ReceiptLine {
  readonly name: string;
  readonly quantity: number;
  /** What the whole line came to. */
  readonly price: number;
}

/** What a read found: nothing is saved until the person confirms it. `date` is `YYYY-MM-DD` or null. */
export interface ReceiptRead {
  readonly lines: readonly ReceiptLine[];
  readonly total: number | null;
  readonly date: string | null;
}

export interface ReceiptSave {
  readonly shop: StoreId;
  readonly date: string;
  readonly total: number | null;
  readonly lines: readonly ReceiptLine[];
}
