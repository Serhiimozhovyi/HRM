import { ChangeDetectionStrategy, Component, OnDestroy, inject, input, model, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { OnboardingService, PersonDto } from 'api';
import { UiButton, UiFormField } from 'ui';
import { Subject, Subscription, catchError, debounceTime, distinctUntilChanged, of, switchMap } from 'rxjs';

/**
 * Вибір людини за фрагментом імені чи email (`GET /onboarding/people`): наставник, керівник, обліковий запис новачка.
 * `userId` — двосторонній зв'язок; `name` — відоме ім'я поточного значення.
 */
@Component({
  selector: 'app-person-picker',
  imports: [TranslocoPipe, UiFormField, UiButton],
  template: `
    <ui-form-field #f [label]="label()" [hint]="hint()">
      @if (userId() && !searching()) {
        <div class="chosen" data-test="person-chosen">
          <span>{{ shownName() }}</span>
          <button uiButton variant="ghost" size="sm" type="button" (click)="clear()" data-test="person-clear">{{ 'onboarding.person.change' | transloco }}</button>
        </div>
      } @else {
        <input [id]="f.controlId" type="search" autocomplete="off" [placeholder]="'onboarding.person.placeholder' | transloco"
               (input)="onInput($any($event.target).value)" data-test="person-input" />
        @if (results().length) {
          <ul class="results">
            @for (p of results(); track p.userId) {
              <li><button type="button" (click)="pick(p)" [attr.data-test]="'person-option'">
                <strong>{{ p.name }}</strong> <span class="ui-mute">{{ p.email }}</span></button></li>
            }
          </ul>
        } @else if (asked() && !loading()) {
          <span class="ui-mute small">{{ 'onboarding.person.none' | transloco }}</span>
        }
      }
    </ui-form-field>
  `,
  styles: `
    :host { display: block; }
    .chosen { display: flex; align-items: center; gap: 8px; min-height: 34px; font-size: 13px; }
    .results { list-style: none; margin: 0; padding: 4px; border: 1px solid var(--ui-line); border-radius: 7px; background: var(--ui-bg); max-height: 180px; overflow: auto; }
    .results button { width: 100%; text-align: left; border: 0; background: none; padding: 6px 8px; border-radius: 6px; cursor: pointer; font: 13px var(--ui-sans); display: flex; gap: 8px; }
    .results button:hover { background: var(--ui-bg-3); }
    .small { font-size: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PersonPicker implements OnDestroy {
  readonly label = input.required<string>();
  readonly hint = input('');
  readonly name = input('');
  readonly userId = model<string | null>(null);

  private readonly api = inject(OnboardingService);
  protected readonly results = signal<PersonDto[]>([]);
  protected readonly loading = signal(false);
  protected readonly asked = signal(false);
  protected readonly searching = signal(false);
  private readonly picked = signal<string | null>(null);
  private readonly query$ = new Subject<string>();
  private readonly sub: Subscription = this.query$.pipe(
    debounceTime(250), distinctUntilChanged(),
    switchMap((q) => {
      if (q.trim().length < 2) { this.asked.set(false); return of<PersonDto[]>([]); }
      this.loading.set(true);
      return this.api.searchOnboardingPeople({ q }).pipe(catchError(() => of<PersonDto[]>([])));
    }),
  ).subscribe({
    next: (list) => { this.results.set(list); this.loading.set(false); this.asked.set(true); },
    error: () => this.loading.set(false),
  });

  protected shownName(): string { return this.picked() ?? this.name() ?? ''; }
  protected onInput(v: string): void { this.query$.next(v); }

  protected pick(p: PersonDto): void {
    this.picked.set(p.name);
    this.userId.set(p.userId);
    this.results.set([]);
    this.asked.set(false);
    this.searching.set(false);
  }

  protected clear(): void {
    this.userId.set(null);
    this.picked.set(null);
    this.searching.set(true);
  }

  ngOnDestroy(): void { this.sub.unsubscribe(); }
}
