import {ChangeDetectionStrategy, Component, inject, type OnInit, signal} from '@angular/core';
import {
  AlertComponent,
  CheckboxComponent,
  ListItemRowComponent,
  ListSectionComponent,
  ToastService,
} from '@lifekit-hq/ui';

import {activeRegion, loadRegion} from '../../core/region/region';
import {HouseholdApi, type HouseholdSettings} from './household.api';

/**
 * The household's region, which of its shops the household uses (My shops), and which language packs read typed list words. A pack is a plug-in: turning one on lets the List read
 * its grocery words, units and counts; the app works without any of them.
 */
@Component({
  selector: 'bk-household-section',
  imports: [AlertComponent, CheckboxComponent, ListItemRowComponent, ListSectionComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (failed()) {
      <cmn-alert title="Household settings did not load. Check your connection." variant="error" />
    }
    @if (settings(); as current) {
      <cmn-list-section heading="Region" card>
        <cmn-list-item-row [label]="regionName()" />
      </cmn-list-section>
      <cmn-list-section heading="My shops" card data-testid="my-shops">
        @for (shop of current.shops; track shop.slug) {
          <cmn-list-item-row [label]="shop.name">
            <cmn-checkbox
              [checked]="shop.enabled"
              [label]="(shop.enabled ? 'Turn off ' : 'Turn on ') + shop.name"
              (changed)="toggleShop(current, shop.slug, $event)"
              avatar
            />
          </cmn-list-item-row>
        }
      </cmn-list-section>
      <cmn-list-section heading="Language packs" card data-testid="language-packs">
        @for (pack of current.packs; track pack.id) {
          <cmn-list-item-row [label]="pack.name">
            <cmn-checkbox
              [checked]="pack.enabled"
              [label]="(pack.enabled ? 'Turn off ' : 'Turn on ') + pack.name"
              (changed)="toggle(current, pack.id, $event)"
              avatar
            />
          </cmn-list-item-row>
        }
      </cmn-list-section>
    }
  `,
})
export class HouseholdSectionComponent implements OnInit {
  private readonly api = inject(HouseholdApi);
  private readonly toast = inject(ToastService);

  protected readonly settings = signal<HouseholdSettings | null>(null);
  protected readonly failed = signal(false);
  protected readonly regionName = (): string => activeRegion().name;

  public ngOnInit(): void {
    this.api.read().then(
      settings => this.settings.set(settings),
      () => this.failed.set(true)
    );
  }

  protected async toggleShop(current: HouseholdSettings, slug: string, on: boolean): Promise<void> {
    const slugs = current.shops
      .filter(shop => (shop.slug === slug ? on : shop.enabled))
      .map(s => s.slug);
    try {
      this.settings.set(await this.api.setShops(slugs));
      // Cards, History and the pickers read the chosen shops from the region.
      await loadRegion();
    } catch {
      this.toast.error('Could not change your shops. Try again.');
      this.settings.set({...current});
    }
  }

  protected async toggle(current: HouseholdSettings, id: string, on: boolean): Promise<void> {
    const ids = current.packs.filter(pack => (pack.id === id ? on : pack.enabled)).map(p => p.id);
    try {
      this.settings.set(await this.api.setPacks(ids));
    } catch {
      this.toast.error('Could not change the language packs. Try again.');
      this.settings.set({...current});
    }
  }
}
