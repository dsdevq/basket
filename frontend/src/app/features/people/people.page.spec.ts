import {type ComponentFixture, TestBed} from '@angular/core/testing';

import {AuthApi} from '../../core/auth/auth.api';
import {PeoplePage} from './people.page';

const MEMBERS = [
  {id: '1', displayName: 'Denys', role: 'owner', createdAt: '2026-11-03T09:00:00Z'},
  {id: '2', displayName: 'Anna', role: 'member', createdAt: '2026-11-03T09:30:00Z'},
];

/** `cmn-async-state` keeps a shown skeleton up for a moment, so wait until the loading notice is gone. */
async function loaded(fixture: ComponentFixture<unknown>): Promise<void> {
  await vi.waitFor(() => {
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Loading');
  });
}

async function render(api: Partial<AuthApi>) {
  TestBed.configureTestingModule({providers: [{provide: AuthApi, useValue: api}]});
  const fixture = TestBed.createComponent(PeoplePage);
  fixture.detectChanges();
  await fixture.whenStable();
  await loaded(fixture);
  return {fixture, host: fixture.nativeElement as HTMLElement};
}

describe('PeoplePage', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('lists everyone in the basket with their role', async () => {
    const {host} = await render({members: vi.fn().mockResolvedValue(MEMBERS)});

    const text = host.textContent ?? '';
    expect(text).toContain('Denys');
    expect(text).toContain('Owner');
    expect(text).toContain('Anna');
    expect(text).toContain('Member');
  });

  it('has no invite controls', async () => {
    const {host} = await render({members: vi.fn().mockResolvedValue(MEMBERS)});

    expect(host.textContent).not.toContain('Invite someone');
    expect(host.textContent).not.toContain('Cancel link');
  });

  it('offers a retry when the people do not load', async () => {
    const {host} = await render({members: vi.fn().mockRejectedValue(new Error('offline'))});

    expect(host.textContent).toContain('Could not load people');
  });
});
