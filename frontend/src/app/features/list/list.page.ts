import {DOCUMENT, NgTemplateOutlet} from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  type OnInit,
  signal,
} from '@angular/core';
import {takeUntilDestroyed, toSignal} from '@angular/core/rxjs-interop';
import {FormControl, FormGroup, ReactiveFormsModule} from '@angular/forms';
import {
  AlertComponent,
  AsyncStateComponent,
  type AsyncStateStatus,
  ButtonComponent,
  CheckboxComponent,
  CmnDialogService,
  CmnDrawerService,
  EmptyStateComponent,
  InputComponent,
  ListItemRowComponent,
  ListSectionComponent,
  PageComponent,
  SkeletonComponent,
  TagComponent,
  ToastService,
} from '@lifekit-hq/ui';
import {
  catchError,
  debounceTime,
  defer,
  firstValueFrom,
  fromEvent,
  interval,
  of,
  switchMap,
} from 'rxjs';

import {shopName} from '../../core/region/region';
import {ComposerBarComponent} from '../../core/shell/composer-bar.component';
import {HabitsStore} from '../habits/habits.store';
import {
  MatchSheetComponent,
  type MatchSheetData,
  type MatchSheetResult,
} from '../prices/match.sheet';
import type {Product, ProductStore, StoreId} from '../prices/prices.model';
import type {AliasProposal} from '../prices/prices.model';
import {PricesStore} from '../prices/prices.store';
import {StoreLinkSheetComponent} from '../prices/store-link.sheet';
import {toCheckRows} from '../prices/to-check';
import {shelfTiles} from '../shelf/shelf-format';
import {type GuessData, GuessSheetComponent} from './guess.sheet';
import {
  type ItemAction,
  type ItemActionsData,
  ItemActionsSheetComponent,
} from './item-actions.sheet';
import {fold, matchedAlias, productMatches} from './link-format';
import {ListApi} from './list.api';
import type {ListItem, Reading} from './list.model';
import {ListStore} from './list.store';
import {ListPhotoComponent} from './list-photo.component';
import {type ProductLinkData, ProductLinkSheetComponent} from './product-link.sheet';

/** How often the list re-reads while the page is open and visible, so the other person's changes show. */
const REFRESH_MS = 15_000;

/** Fewest typed letters before the add bar offers Guess. */
const MIN_GUESS_LENGTH = 2;

/** How many "usually bought" suggestions the basket shows at once. */
const USUAL_SHOWN = 5;

/** How long typing pauses before the words are read again by the server. */
const READ_DEBOUNCE_MS = 250;

/** "Is this <product>?": from the server's reading of a typed line, or from a receipt that paired the same words with a product. */
interface Question {
  readonly productId: string;
  readonly name: string;
  /** The words the answer is about: what the matcher read, or the receipt's. */
  readonly words: string;
  readonly proposal: AliasProposal | null;
}

/** How many Shelf products the composer offers while typing. */
const SUGGESTIONS_SHOWN = 4;

@Component({
  selector: 'bk-list-page',
  imports: [
    NgTemplateOutlet,
    AlertComponent,
    AsyncStateComponent,
    ReactiveFormsModule,
    ComposerBarComponent,
    ButtonComponent,
    CheckboxComponent,
    EmptyStateComponent,
    InputComponent,
    ListItemRowComponent,
    ListPhotoComponent,
    ListSectionComponent,
    PageComponent,
    SkeletonComponent,
    TagComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <cmn-page [reload]="reload" kind="list" fill>
      @if (store.waiting(); as waiting) {
        <cmn-alert
          [title]="
            waiting +
            (waiting === 1 ? ' change' : ' changes') +
            ' waiting to send. Sent when there is a signal.'
          "
          variant="warning"
        />
      }
      <cmn-async-state
        [emptySubMessage]="emptyBody"
        [status]="asyncStatus()"
        [keepContent]="false"
        [crossfade]="false"
        (retry)="store.load()"
        errorMessage="The list did not load. Check your connection."
        class="contents"
        retryable
      >
        <cmn-skeleton shape="section" skeleton />
        @if (!store.items().length) {
          <cmn-empty-state
            [subMessage]="emptyBody"
            icon="ShoppingBasket"
            message="Nothing on the list"
          />
        }
        @if (aldiQuestions().length; as waiting) {
          <cmn-list-section heading="To check" card data-testid="to-check">
            <cmn-list-item-row
              [label]="aldiQuestions()[0].product.name"
              [sublabel]="'Same product at Aldi? · ' + waitingText(waiting)"
              [action]="true"
              (activated)="answerAldi()"
            />
          </cmn-list-section>
        }
        @if (store.available().length) {
          <cmn-list-section [heading]="'To buy · ' + store.available().length" card>
            @for (item of store.available(); track item.id) {
              <ng-container
                [ngTemplateOutlet]="row"
                [ngTemplateOutletContext]="{$implicit: item}"
              />
            }
          </cmn-list-section>
        }
        @if (usually().length) {
          <cmn-list-section heading="Usually bought" card>
            @for (habit of usually(); track habit.productId) {
              <cmn-list-item-row
                [label]="habit.name"
                [sublabel]="'Bought on ' + habit.boughtIn + ' trips'"
              >
                <cmn-button
                  [aria-label]="'Add ' + habit.name + ' to the list'"
                  (clicked)="addUsual(habit.productId)"
                  actions
                  variant="ghost"
                  icon="Plus"
                />
              </cmn-list-item-row>
            }
          </cmn-list-section>
        }
        @if (store.unavailable().length) {
          <cmn-list-section
            [heading]="'Unavailable · ' + store.unavailable().length"
            card
            data-testid="unavailable"
          >
            <!-- With nothing ticked, Done shopping sits here: a trip that found nothing is closed too. -->
            @if (!store.done().length) {
              <cmn-button
                [loading]="store.closing()"
                (clicked)="finish()"
                cmnListSectionAside
                variant="primary"
                icon="CheckCheck"
                >Done shopping</cmn-button
              >
            }
            @for (item of store.unavailable(); track item.id) {
              <ng-container
                [ngTemplateOutlet]="row"
                [ngTemplateOutletContext]="{$implicit: item}"
              />
            }
          </cmn-list-section>
        }
        @if (store.done().length) {
          <cmn-list-section [heading]="'Ticked · ' + store.done().length" card>
            <cmn-button
              [loading]="store.closing()"
              (clicked)="finish()"
              cmnListSectionAside
              variant="primary"
              icon="CheckCheck"
              >Done shopping</cmn-button
            >
            @for (item of store.done(); track item.id) {
              <ng-container
                [ngTemplateOutlet]="row"
                [ngTemplateOutletContext]="{$implicit: item}"
              />
            }
          </cmn-list-section>
        }
      </cmn-async-state>
      <bk-composer-bar>
        @if (reads(); as read) {
          <cmn-list-section heading="basket reads" class="mb-cmn-2 block" card>
            <cmn-list-item-row [label]="read.text" [sublabel]="read.detail" data-testid="reading" />
          </cmn-list-section>
        }
        @if (suggestions().length) {
          <cmn-list-section heading="On your Shelf" class="mb-cmn-2 block" card>
            @for (tile of suggestions(); track tile.product.id) {
              <cmn-list-item-row
                [label]="tile.product.name"
                [sublabel]="alsoCalled(tile.product)"
                [action]="true"
                (activated)="addSuggestion(tile.product)"
              >
                <bk-list-photo [name]="tile.product.name" [src]="tile.imageUrl" avatar />
              </cmn-list-item-row>
            }
          </cmn-list-section>
        }
        @if (offerGuess()) {
          <cmn-list-section heading="Guess" class="mb-cmn-2 block" card>
            <cmn-list-item-row
              label="Nothing on your Shelf matches"
              sublabel="Guess searches the shops' catalogue"
              data-testid="offer-guess"
            >
              <cmn-button
                [loading]="store.adding()"
                (clicked)="addAndGuess()"
                actions
                variant="secondary"
                icon="Sparkles"
                >Add and guess</cmn-button
              >
            </cmn-list-item-row>
          </cmn-list-section>
        }
        <form [formGroup]="form" (ngSubmit)="add()" class="flex items-center gap-cmn-2">
          <cmn-input
            formControlName="text"
            class="min-w-0 flex-1"
            aria-label="Add an item"
            placeholder="Add an item"
            enterkeyhint="done"
            autocomplete="off"
          />
          <cmn-button [loading]="store.adding()" type="submit" variant="primary" icon="Plus"
            >Add</cmn-button
          >
        </form>
      </bk-composer-bar>
    </cmn-page>

    <ng-template #row let-item>
      <cmn-list-item-row
        [label]="item.text"
        [sublabel]="sublabel(item)"
        [dimmed]="item.checked || item.unavailable"
        [swipeLeading]="{
          label: item.checked ? 'Untick' : 'Tick',
          icon: item.checked ? 'Undo' : 'Check',
          tone: 'positive',
        }"
        [swipeTrailing]="{label: 'Delete', icon: 'Trash2', tone: 'danger'}"
        (swipeLeadingAction)="toggle(item, !item.checked)"
        (swipeTrailingAction)="remove(item)"
        class="[&_.truncate]:overflow-visible [&_.truncate]:whitespace-normal [&_.truncate]:break-words"
      >
        @if (item.quantity) {
          <cmn-tag meta variant="info">×{{ item.quantity }}</cmn-tag>
        }
        @if (!item.productId) {
          <cmn-tag meta variant="warning">Not linked</cmn-tag>
        }
        @if (shop(item); as name) {
          <cmn-tag meta variant="neutral">{{ name }}</cmn-tag>
        }
        <cmn-checkbox
          [checked]="item.checked"
          [label]="(item.checked ? 'Untick ' : 'Tick ') + item.text"
          (changed)="toggle(item, $event)"
          avatar
        />
        <bk-list-photo [name]="item.text" [src]="item.imageUrl" avatar />
        @if (guessOn() && !item.productId && !item.checked && !question(item)) {
          <cmn-button
            [aria-label]="'Guess the product for ' + item.text"
            (clicked)="guess(item)"
            actions
            variant="ghost"
            icon="Sparkles"
            >Guess</cmn-button
          >
        }
        <cmn-button
          [aria-label]="'More for ' + item.text"
          (clicked)="more(item)"
          actions
          variant="ghost"
          icon="Ellipsis"
        />
      </cmn-list-item-row>
      @if (question(item); as ask) {
        <cmn-list-item-row [label]="'Is this ' + ask.name + '?'" data-testid="is-this">
          <cmn-button
            [aria-label]="'Yes, ' + item.text + ' is ' + ask.name"
            (clicked)="yes(item, ask)"
            actions
            variant="secondary"
            icon="Check"
            >Yes</cmn-button
          >
          <cmn-button
            [aria-label]="'No, keep ' + item.text + ' as typed'"
            (clicked)="no(item, ask)"
            actions
            variant="ghost"
            >No</cmn-button
          >
        </cmn-list-item-row>
      }
    </ng-template>
  `,
})
export class ListPage implements OnInit {
  private readonly drawer = inject(CmnDrawerService);
  private readonly dialog = inject(CmnDialogService);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly habits = inject(HabitsStore);
  private readonly prices = inject(PricesStore);
  private readonly toast = inject(ToastService);
  private readonly api = inject(ListApi);

  protected readonly store = inject(ListStore);

  /**
   * What is usually bought and not already waiting on the list, as one-tap adds: the recent-items suggestions of AnyList and
   * OurGroceries. A handful, the most bought first, so the list stays the page's subject.
   */
  protected readonly usually = computed(() => {
    const waiting = new Set(
      this.store.toBuy().flatMap(item => (item.productId ? [item.productId] : []))
    );
    return this.habits
      .usual()
      .filter(habit => !waiting.has(habit.productId))
      .slice(0, USUAL_SHOWN);
  });

  /** Aldi's suggested pages nobody has answered, the most-bought product first: the questions the To check row asks. */
  protected readonly aldiQuestions = computed(() =>
    toCheckRows(this.prices.products(), this.habits.byProduct()).filter(
      row => row.entry.store === 'aldi'
    )
  );

  protected readonly emptyBody = 'Add the first thing you need. Everyone on the list sees it.';

  /** The store's load state in the words `cmn-async-state` takes. */
  protected readonly asyncStatus = computed<AsyncStateStatus>(() => {
    const status = this.store.status();
    return status === 'ready' ? 'success' : status;
  });

  protected readonly text = new FormControl('', {nonNullable: true});
  protected readonly form = new FormGroup({text: this.text});

  protected readonly typed = toSignal(this.text.valueChanges, {initialValue: ''});

  /** Whether this basket has a Guess provider; without a key the button is nowhere. */
  protected readonly guessOn = signal(false);

  /** What the server reads in the words being typed, once typing pauses; null when nothing is typed or it could not be read. */
  protected readonly reading = toSignal(
    this.text.valueChanges.pipe(
      debounceTime(READ_DEBOUNCE_MS),
      switchMap(value =>
        value.trim()
          ? defer(() => this.api.read(value.trim())).pipe(catchError(() => of(null)))
          : of(null)
      )
    ),
    {initialValue: null as Reading | null}
  );

  /** Shelf products whose name or other name matches what is typed (Cyrillic or Latin), with their photos, for a one-tap add. */
  protected readonly suggestions = computed(() => {
    const query = this.typed().trim();
    if (!query) {
      return [];
    }
    // The products the server's reading found (through the language packs) come first, then the ones whose names contain the words.
    const read = new Set(this.reading()?.matches.map(match => match.productId));
    const products = this.prices.products();
    const matching = [
      ...products.filter(product => read.has(product.id)),
      ...products.filter(product => !read.has(product.id) && productMatches(product, query)),
    ];
    return shelfTiles(matching, 'all').slice(0, SUGGESTIONS_SHOWN);
  });

  /** Typing something that reads as no Shelf product: Guess is offered beside Add, which would only keep the words as typed. */
  protected readonly offerGuess = computed(() => {
    const read = this.reading();
    return (
      this.guessOn() &&
      this.typed().trim().length >= MIN_GUESS_LENGTH &&
      read !== null &&
      !read.matches.length &&
      !this.suggestions().length
    );
  });

  /**
   * The "basket reads" panel: the quantity and note taken out of the words, and the Shelf products that fit. Absent when there is
   * nothing to say beyond what was typed.
   */
  protected readonly reads = computed(() => {
    const read = this.reading();
    if (!read || !this.typed().trim()) {
      return null;
    }
    const detail = [
      read.quantity ? `Quantity ${read.quantity}` : null,
      read.note ? `Note: ${read.note}` : null,
    ]
      .filter(Boolean)
      .join(' · ');
    return detail ? {text: read.text, detail} : null;
  });

  /** Pull to refresh on this tab root: the shell's pull gesture calls it and waits for the promise. */
  protected readonly reload = async (): Promise<void> => {
    await Promise.all([this.store.load(), this.habits.load()]);
  };

  public ngOnInit(): void {
    void this.store.load();
    if (this.prices.status() !== 'ready') {
      void this.prices.load(true);
    }
    void this.habits.load();
    void this.api.guessAvailable().then(
      on => this.guessOn.set(on),
      () => this.guessOn.set(false)
    );
    interval(REFRESH_MS)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => {
        if (this.document.visibilityState === 'visible') {
          void this.store.load(true);
          void this.habits.load();
        }
      });
    // Edits made with no signal go the moment the phone is back online, not on the next refresh.
    const view = this.document.defaultView;
    if (view) {
      fromEvent(view, 'online')
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe(() => void this.store.load(true));
    }
    fromEvent(this.document, 'visibilitychange')
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => {
        if (this.document.visibilityState === 'visible') {
          void this.store.load(true);
          void this.habits.load();
        }
      });
  }

  protected async add(): Promise<void> {
    const value = this.text.value.trim();
    if (!value) {
      return;
    }
    const before = new Set(this.store.items().map(item => item.id));
    if (await this.store.add(value)) {
      this.text.reset('');
      this.offerUndo(before);
    }
  }

  /** Adds the typed words as a line and, if the server did not already know them, asks Guess about it. */
  protected async addAndGuess(): Promise<void> {
    const value = this.text.value.trim();
    if (!value) {
      return;
    }
    const before = new Set(this.store.items().map(item => item.id));
    if (await this.store.add(value)) {
      this.text.reset('');
      const line = this.store.items().find(item => !before.has(item.id));
      if (line && !line.productId) {
        this.guess(line);
      }
    }
  }

  /** Opens Guess for a typed line: it asks the server at once and shows the products it found. */
  protected guess(item: ListItem): void {
    this.drawer.open<boolean, GuessData>(GuessSheetComponent, {
      title: `Guess “${item.text}”`,
      data: {item},
      mode: 'sheet',
    });
  }

  /** "Also called …" under a suggestion that matched on another name of the product, so it is clear why it is listed. */
  protected alsoCalled(product: Product): string | null {
    const name = matchedAlias(product, this.typed());
    return name ? `Also called “${name}”` : null;
  }

  /**
   * One tap on a suggestion puts the product on the list as its own line, with its photo, and keeps the quantity and note the
   * "basket reads" panel showed for the typed words.
   */
  protected async addSuggestion(product: Product): Promise<void> {
    const read = this.reads() ? this.reading() : null;
    const before = new Set(this.store.items().map(item => item.id));
    if (await this.store.addProduct(product.id, null)) {
      this.text.reset('');
      // A product already waiting answers with its own line; its quantity and note are the household's, not this reading's.
      const line = this.store
        .items()
        .find(item => !before.has(item.id) && item.productId === product.id);
      if (line && read) {
        await this.store.setDetails(line, read.quantity, read.note);
      }
    }
  }

  /**
   * Words that are exactly a saved alias are linked to the product by the server as the line is added. Say so, with Undo, which takes
   * that new line back. Nothing is offered when the product was already waiting (nothing new was added) or the line was only queued.
   */
  private offerUndo(before: ReadonlySet<string>): void {
    const line = this.store.items().find(item => !before.has(item.id) && item.productId);
    const product = line && this.prices.products().find(p => p.id === line.productId);
    if (line && product) {
      this.toast.info(`Added as ${product.name}`, {
        action: {label: 'Undo', run: () => this.remove(line)},
      });
    }
  }

  /** The question a typed line asks: the server's reading of its words, else a receipt that paired the same words with a product. */
  protected question(item: ListItem): Question | null {
    if (item.checked || item.productId) {
      return null;
    }
    if (item.suggestion) {
      return {...item.suggestion, proposal: null};
    }
    const key = fold(item.text);
    const proposal = this.prices.proposals().find(p => fold(p.text) === key);
    return proposal
      ? {productId: proposal.productId, name: proposal.productName, words: proposal.text, proposal}
      : null;
  }

  /** Yes: the line is linked to the product and its words are saved as another name of it. */
  protected async yes(item: ListItem, ask: Question): Promise<void> {
    if (await this.store.linkProduct(item, ask.productId, true)) {
      void this.prices.load(true);
    }
  }

  /** No: the line stays as typed and the pair is not asked again. */
  protected async no(item: ListItem, ask: Question): Promise<void> {
    await (ask.proposal
      ? this.prices.rejectProposal(ask.proposal)
      : this.store.declineSuggestion(item, ask.productId, ask.words));
  }

  protected waitingText(count: number): string {
    return count === 1 ? '1 product waits' : `${count} products wait`;
  }

  /**
   * Opens the match sheet for the most-bought product with Aldi proposals. After a yes, or a no on its last proposal, the sheet
   * moves on to the next such product; closing it any other way returns to the list.
   */
  protected async answerAldi(): Promise<void> {
    for (let row = this.aldiQuestions()[0]; row; row = this.aldiQuestions()[0]) {
      const {product, entry} = row;
      const ref = this.drawer.open<MatchSheetResult, MatchSheetData>(MatchSheetComponent, {
        title: `${product.name} at ${entry.name}`,
        data: {product, entry, closeWhenDone: true},
        mode: 'sheet',
      });
      const result = await firstValueFrom(ref.afterClosed(), {defaultValue: undefined});
      if (result === 'paste') {
        this.drawer.open<boolean, {product: Product; entry: ProductStore}>(
          StoreLinkSheetComponent,
          {
            title: `${product.name} at ${entry.name}`,
            data: {product, entry},
            mode: 'sheet',
          }
        );
        return;
      }
      if (result !== 'answered') {
        return;
      }
    }
  }

  protected addUsual(productId: string): void {
    void this.store.addProduct(productId, null);
  }

  /**
   * The shop chip of a row: where a ticked line was bought, where an unavailable one was not found, else the shop an open line was
   * picked from.
   */
  protected shop(item: ListItem): string | null {
    const store: StoreId | null = item.checked
      ? item.boughtStore
      : item.unavailable
        ? item.unavailableStore
        : item.store;
    return store ? shopName(store) : null;
  }

  /** The line under a row's name: its note first, then who added it. */
  protected sublabel(item: ListItem): string {
    return item.note ? `${item.note} · ${item.addedBy.name}` : item.addedBy.name;
  }

  protected toggle(item: ListItem, checked: boolean): void {
    void this.store.toggle(item, checked);
  }

  protected remove(item: ListItem): void {
    void this.store.remove(item);
  }

  /**
   * Done shopping: after a confirm, the ticked items, and the lines marked unavailable, become a trip in the history. The ticked
   * items leave the list; the rest stay, the unavailable ones to buy again.
   */
  protected async finish(): Promise<void> {
    const confirmed = await firstValueFrom(
      this.dialog.confirm({
        title: 'Done shopping?',
        message: this.closingMessage(),
        confirmLabel: 'Done shopping',
      }),
      {defaultValue: false}
    );
    if (confirmed) {
      if (await this.store.closeTrip()) {
        void this.habits.load();
      }
    }
  }

  /** What Done shopping files and what stays, in the confirm's words. */
  private closingMessage(): string {
    const ticked = this.store.done().length;
    const unavailable = this.store.unavailable().length;
    const left = this.store.toBuy().length;
    const filed = [
      ...(ticked ? [ticked === 1 ? '1 ticked item' : `${ticked} ticked items`] : []),
      ...(unavailable ? [`${unavailable} marked unavailable`] : []),
    ].join(' and ');
    const goes = ticked + unavailable === 1 ? 'goes' : 'go';
    return (
      `${filed} ${goes} to History` +
      (left ? `. The ${left} not ticked stay on the list.` : '. The list will be empty.')
    );
  }

  protected async more(item: ListItem): Promise<void> {
    const ask = this.question(item);
    const ref = this.drawer.open<ItemAction, ItemActionsData>(ItemActionsSheetComponent, {
      title: item.text,
      data: {item, question: ask?.name ?? null, guess: this.guessOn()},
      mode: 'sheet',
    });
    const action = await firstValueFrom(ref.afterClosed(), {defaultValue: undefined});
    if (action === 'delete') {
      this.remove(item);
    } else if (action === 'link') {
      this.link(item);
    } else if (action === 'guess') {
      this.guess(item);
    } else if (action === 'unavailable') {
      void this.markUnavailable(item);
    } else if (action === 'available') {
      void this.store.setUnavailable(item, false);
    } else if (ask && action === 'yes') {
      await this.yes(item, ask);
    } else if (ask && action === 'no') {
      await this.no(item, ask);
    }
  }

  /** Sets the line aside as unavailable here, with Undo: in the shop a mis-tap is easy and the row moves out of sight. */
  private async markUnavailable(item: ListItem): Promise<void> {
    if (await this.store.setUnavailable(item, true)) {
      this.toast.info(`${item.text} marked unavailable`, {
        action: {
          label: 'Undo',
          run: () => {
            const now = this.store.items().find(line => line.id === item.id);
            if (now?.unavailable) {
              void this.store.setUnavailable(now, false);
            }
          },
        },
      });
    }
  }

  /** A typed line has no product: pick one on the Shelf, and say whether to keep the words as another name of it. */
  protected link(item: ListItem): void {
    this.drawer.open<boolean, ProductLinkData>(ProductLinkSheetComponent, {
      title: `Link “${item.text}”`,
      data: {item},
      mode: 'sheet',
    });
  }
}
