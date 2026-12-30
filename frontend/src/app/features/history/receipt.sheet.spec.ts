import {HttpErrorResponse} from '@angular/common/http';
import {type ComponentFixture, TestBed} from '@angular/core/testing';
import {CMN_DRAWER_DATA, CmnDrawerRef} from '@lifekit-hq/ui';

import type {Trip} from './history.model';
import {PhotoShrinker} from './photo-shrinker';
import {ReceiptsApi} from './receipt.api';
import type {ReceiptRead, ReceiptSheetData} from './receipt.model';
import {ReceiptSheetComponent} from './receipt.sheet';

const DATA: ReceiptSheetData = {
  readers: [{id: 'model', name: 'Claude Haiku'}],
  shops: [
    {slug: 'tesco', name: 'Tesco'},
    {slug: 'dunnes', name: 'Dunnes'},
  ],
};

const SHRUNK = new Blob([new Uint8Array([9, 9])], {type: 'image/jpeg'});

const READ: ReceiptRead = {
  lines: [
    {name: 'TESCO WHOLE MILK 2L', quantity: 1, price: 2.15},
    {name: 'BANANAS LOOSE', quantity: 0.74, price: 1.11},
  ],
  total: 3.26,
  date: '2026-12-12',
};

const FILED: Trip = {
  id: 't1',
  closedAt: '2026-12-12T12:00:00Z',
  source: 'receipt_photo',
  total: 3.26,
  items: [],
  unavailable: [],
};

const PHOTO = new File([new Uint8Array([1, 2, 3])], 'receipt.jpg', {type: 'image/jpeg'});

async function settle(fixture: ComponentFixture<unknown>): Promise<void> {
  await new Promise(resolve => setTimeout(resolve, 0));
  fixture.detectChanges();
}

function render(api: Record<string, ReturnType<typeof vi.fn>>, data = DATA) {
  const ref = {close: vi.fn()};
  const shrink = vi.fn(() => Promise.resolve(SHRUNK));
  TestBed.configureTestingModule({
    providers: [
      {provide: ReceiptsApi, useValue: api},
      {provide: PhotoShrinker, useValue: {shrink}},
      {provide: CmnDrawerRef, useValue: ref},
      {provide: CMN_DRAWER_DATA, useValue: data},
    ],
  });
  const fixture = TestBed.createComponent(ReceiptSheetComponent);
  fixture.detectChanges();
  const host = fixture.nativeElement as HTMLElement;
  const choosePhoto = async (): Promise<void> => {
    const input = host.querySelector<HTMLInputElement>('[data-testid="library-input"]');
    Object.defineProperty(input, 'files', {value: [PHOTO], configurable: true});
    input?.dispatchEvent(new Event('change'));
    await settle(fixture);
  };
  const press = async (label: string): Promise<void> => {
    const button = Array.from(host.querySelectorAll('button')).find(b =>
      (b.textContent ?? '').includes(label)
    );
    button?.click();
    await settle(fixture);
  };
  const type = async (input: HTMLInputElement | undefined, value: string): Promise<void> => {
    if (input) {
      input.value = value;
      input.dispatchEvent(new Event('input'));
    }
    await settle(fixture);
  };
  const fields = (): HTMLInputElement[] =>
    Array.from(host.querySelectorAll<HTMLInputElement>('[data-testid="line"] input'));
  return {ref, host, fixture, shrink, choosePhoto, press, type, fields};
}

describe('ReceiptSheetComponent', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('reads nothing until a photo is chosen and Read receipt is tapped', async () => {
    const read = vi.fn().mockResolvedValue(READ);
    const {host, press, choosePhoto} = render(
      {read, save: vi.fn()},
      {
        ...DATA,
        shops: [{slug: 'tesco', name: 'Tesco'}],
      }
    );
    expect(host.querySelector<HTMLButtonElement>('button[type="button"]:disabled')).not.toBeNull();

    await press('Read receipt');
    expect(read).not.toHaveBeenCalled();

    await choosePhoto();
    expect(read).not.toHaveBeenCalled();

    await press('Read receipt');
    expect(read).toHaveBeenCalledTimes(1);
  });

  it('sends the shrunk photo with its shop and reader, then shows every line, the date and the total to check', async () => {
    const read = vi.fn().mockResolvedValue(READ);
    const {host, press, choosePhoto, shrink, fields} = render(
      {read, save: vi.fn()},
      {
        ...DATA,
        shops: [{slug: 'tesco', name: 'Tesco'}],
      }
    );

    await choosePhoto();
    await press('Read receipt');

    expect(shrink).toHaveBeenCalledWith(PHOTO);
    expect(read).toHaveBeenCalledWith('tesco', 'model', SHRUNK);
    expect(fields().map(input => input.value)).toEqual([
      'TESCO WHOLE MILK 2L',
      '1',
      '2.15',
      'BANANAS LOOSE',
      '0.74',
      '1.11',
    ]);
    expect(
      Array.from(host.querySelectorAll<HTMLInputElement>('[data-testid="line"] input')).map(input =>
        input.getAttribute('aria-label')
      )
    ).toEqual([
      'Name of line 1',
      'Quantity of line 1',
      'Price of line 1',
      'Name of line 2',
      'Quantity of line 2',
      'Price of line 2',
    ]);
    expect(
      Array.from(host.querySelectorAll('[data-testid="price-field"]')).map(f =>
        f.textContent?.trim().startsWith('€')
      )
    ).toEqual([true, true]);
    expect(host.querySelector('[data-testid="sum"]')?.textContent).toContain(
      'Lines add up to €3.26.'
    );
  });

  it('saves the corrected lines, not the ones read, and closes with the trip', async () => {
    const read = vi.fn().mockResolvedValue(READ);
    const save = vi.fn().mockResolvedValue(FILED);
    const {ref, press, choosePhoto, type, fields, host} = render(
      {read, save},
      {
        ...DATA,
        shops: [{slug: 'tesco', name: 'Tesco'}],
      }
    );
    await choosePhoto();
    await press('Read receipt');

    await type(fields()[2], '2.25');
    host.querySelector<HTMLButtonElement>('[data-testid="line"]:nth-child(2) button')?.click();
    await press('Save receipt');

    expect(save).toHaveBeenCalledWith({
      shop: 'tesco',
      date: '2026-12-12',
      total: 3.26,
      lines: [{name: 'TESCO WHOLE MILK 2L', quantity: 1, price: 2.25}],
    });
    expect(ref.close).toHaveBeenCalledWith(FILED);
  });

  it('refuses a line with no price before anything is sent', async () => {
    const read = vi.fn().mockResolvedValue(READ);
    const save = vi.fn();
    const {host, press, choosePhoto, type, fields} = render(
      {read, save},
      {
        ...DATA,
        shops: [{slug: 'tesco', name: 'Tesco'}],
      }
    );
    await choosePhoto();
    await press('Read receipt');

    await type(fields()[2], '');
    await press('Save receipt');

    expect(save).not.toHaveBeenCalled();
    expect(host.textContent).toContain('Every line needs a name, a quantity and a price');
  });

  it("says so when today's limit is reached and keeps the photo for another try", async () => {
    const read = vi.fn().mockRejectedValue(
      new HttpErrorResponse({
        status: 429,
        error: {message: 'Reading receipts has reached today’s limit. Try again tomorrow.'},
      })
    );
    const {host, press, choosePhoto} = render(
      {read, save: vi.fn()},
      {
        ...DATA,
        shops: [{slug: 'tesco', name: 'Tesco'}],
      }
    );
    await choosePhoto();

    await press('Read receipt');

    expect(host.textContent).toContain('reached today’s limit');
    expect(host.querySelector('[data-testid="photo-state"]')?.textContent).toContain('receipt.jpg');
  });

  it('shows the reason basket gives when it refuses, and the lost-connection text only when nothing answered', async () => {
    const tooBig = new HttpErrorResponse({
      status: 413,
      error: {message: 'That photo is too large.'},
    });
    const read = vi
      .fn()
      .mockRejectedValueOnce(tooBig)
      .mockRejectedValueOnce(new HttpErrorResponse({status: 0}));
    const {host, press, choosePhoto} = render(
      {read, save: vi.fn()},
      {...DATA, shops: [{slug: 'tesco', name: 'Tesco'}]}
    );
    await choosePhoto();

    await press('Read receipt');
    expect(host.textContent).toContain('That photo is too large.');
    expect(host.textContent).not.toContain('Could not reach basket');

    await press('Read receipt');
    expect(host.textContent).toContain('Could not reach basket');
  });

  it('names the photo only once one is chosen', async () => {
    const {host, choosePhoto} = render({read: vi.fn(), save: vi.fn()});
    expect(host.textContent).not.toContain('No photo yet');
    expect(host.querySelector('[data-testid="photo-state"]')).toBeNull();

    await choosePhoto();

    expect(host.querySelector('[data-testid="photo-state"]')?.textContent).toContain(
      'Photo ready: receipt.jpg'
    );
  });
});
