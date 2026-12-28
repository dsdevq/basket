import {TestBed} from '@angular/core/testing';
import {ToastService} from '@lifekit-hq/ui';

import {HouseholdApi, type HouseholdSettings} from './household.api';
import {HouseholdSectionComponent} from './household.section';

/** BASK-52 adding: Settings under More lists the region and the language packs, and turning one on is one tap. */
const SETTINGS: HouseholdSettings = {
  region: 'ie',
  regionName: 'Ireland',
  packs: [
    {id: 'en', name: 'English', enabled: true},
    {id: 'uk', name: 'Ukrainian', enabled: false},
  ],
};

async function render(api: {read: ReturnType<typeof vi.fn>; setPacks: ReturnType<typeof vi.fn>}) {
  TestBed.configureTestingModule({
    providers: [
      {provide: HouseholdApi, useValue: api},
      {provide: ToastService, useValue: {error: vi.fn()}},
    ],
  });
  const fixture = TestBed.createComponent(HouseholdSectionComponent);
  fixture.detectChanges();
  await vi.waitFor(() => {
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Ireland');
  });
  return fixture;
}

describe('HouseholdSectionComponent', () => {
  it('lists the region and every pack, with the enabled ones ticked', async () => {
    const fixture = await render({read: vi.fn().mockResolvedValue(SETTINGS), setPacks: vi.fn()});

    const text = (fixture.nativeElement as HTMLElement).textContent;
    expect(text).toContain('Ireland');
    expect(text).toContain('English');
    expect(text).toContain('Ukrainian');
    const boxes = [
      ...(fixture.nativeElement as HTMLElement).querySelectorAll('[role="checkbox"]'),
    ] as HTMLElement[];
    expect(boxes.map(box => box.getAttribute('aria-checked') === 'true')).toEqual([true, false]);
  });

  it('turns a pack on by sending every pack that should be on', async () => {
    const setPacks = vi.fn().mockResolvedValue({
      ...SETTINGS,
      packs: SETTINGS.packs.map(pack => ({...pack, enabled: true})),
    });
    const fixture = await render({read: vi.fn().mockResolvedValue(SETTINGS), setPacks});

    const boxes = (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLElement>(
      '[role="checkbox"]'
    );
    boxes[1]?.click();
    await vi.waitFor(() => expect(setPacks).toHaveBeenCalledWith(['en', 'uk']));
  });
});
