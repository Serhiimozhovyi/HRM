import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe } from '@jsverse/transloco';
import { CandidateListItemDto, RecruitingService } from 'api';
import { Subject, catchError, debounceTime, distinctUntilChanged, map, of, switchMap } from 'rxjs';
import { UiFormField } from 'ui';
import { SEARCH_DELAY } from '../../../core/search-field';

/** Вибір наявного кандидата в діалозі: результати з'являються під час набору, порожнє поле показує останніх доданих. */
@Component({
  selector: 'app-candidate-search',
  imports: [TranslocoPipe, UiFormField],
  template: `
    <ui-form-field #q [label]="label()" [hint]="'apply.searchHint' | transloco">
      <input [id]="q.controlId" type="search" autocomplete="off" (input)="term$.next($any($event.target).value.trim())" data-test="pick-search" />
    </ui-form-field>
    @if (results(); as list) {
      <ul aria-live="polite">
        @for (c of list; track c.id) {
          <li>
            <label>
              <input type="radio" name="pick" [value]="c.id" [checked]="selected() === c.id" (change)="choose(c.id)" data-test="pick-option" />
              <span>{{ c.fullName }}</span>
              <span class="ui-mute">{{ c.email }} {{ c.phones.join(', ') }}</span>
            </label>
          </li>
        } @empty { <li class="ui-mute" data-test="pick-empty">{{ 'apply.nothing' | transloco }}</li> }
      </ul>
    }
  `,
  styles: `
    :host { display: flex; flex-direction: column; gap: 10px; }
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; max-height: 220px; overflow: auto; font-size: 13px; }
    li label { display: flex; gap: 8px; align-items: baseline; cursor: pointer; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CandidateSearch implements OnInit {
  readonly label = input.required<string>();
  /** Кандидат, якого не пропонуємо (сама картка під час об'єднання). */
  readonly exclude = input<string | null>(null);
  readonly picked = output<string | null>();

  private readonly api = inject(RecruitingService);
  private readonly destroyRef = inject(DestroyRef);
  protected readonly term$ = new Subject<string>();
  protected readonly results = signal<CandidateListItemDto[] | null>(null);
  protected readonly selected = signal<string | null>(null);

  ngOnInit(): void {
    this.find('').subscribe((r) => this.results.update((now) => now ?? r));
    this.term$.pipe(debounceTime(SEARCH_DELAY), distinctUntilChanged(), switchMap((t) => this.find(t)), takeUntilDestroyed(this.destroyRef))
      .subscribe((r) => {
        this.results.set(r);
        if (!r.some((c) => c.id === this.selected())) this.choose(null);
      });
  }

  private find(term: string) {
    return this.api.listCandidates({ search: term || undefined, limit: 20 }).pipe(
      map((p) => p.items.filter((c) => c.id !== this.exclude())), catchError(() => of<CandidateListItemDto[]>([])));
  }

  protected choose(id: string | null): void {
    if (id === this.selected()) return;
    this.selected.set(id);
    this.picked.emit(id);
  }
}
