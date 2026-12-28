import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  type OnInit,
  signal,
} from '@angular/core';
import {
  AsyncStateComponent,
  type AsyncStateStatus,
  ListItemRowComponent,
  ListSectionComponent,
  PageComponent,
  SkeletonComponent,
} from '@lifekit-hq/ui';

import {AuthApi} from '../../core/auth/auth.api';
import type {Member} from '../../core/auth/session.model';

/** Owner only: who is in. People get in through the lifekit account, so there is nothing to invite here. */
@Component({
  selector: 'bk-people-page',
  imports: [
    AsyncStateComponent,
    ListItemRowComponent,
    ListSectionComponent,
    PageComponent,
    SkeletonComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <cmn-page kind="list">
      <cmn-async-state
        [status]="asyncStatus()"
        [keepContent]="false"
        [crossfade]="false"
        (retry)="load()"
        emptySubMessage="Nobody else has signed in yet."
        errorMessage="Could not load people. Check your connection."
        class="contents"
        retryable
      >
        <cmn-skeleton shape="section" skeleton />
        <cmn-list-section heading="In basket" card>
          @for (member of members(); track member.id) {
            <cmn-list-item-row
              [label]="member.displayName"
              [sublabel]="member.role === 'owner' ? 'Owner' : 'Member'"
            />
          }
        </cmn-list-section>
      </cmn-async-state>
    </cmn-page>
  `,
})
export class PeoplePage implements OnInit {
  private readonly api = inject(AuthApi);

  protected readonly members = signal<readonly Member[]>([]);
  protected readonly loading = signal(true);
  protected readonly failed = signal(false);

  protected readonly asyncStatus = computed<AsyncStateStatus>(() => {
    if (this.loading()) {
      return 'loading';
    }
    return this.failed() ? 'error' : 'success';
  });

  public ngOnInit(): void {
    void this.load();
  }

  protected async load(): Promise<void> {
    try {
      this.members.set(await this.api.members());
      this.failed.set(false);
    } catch {
      this.failed.set(true);
    } finally {
      this.loading.set(false);
    }
  }
}
