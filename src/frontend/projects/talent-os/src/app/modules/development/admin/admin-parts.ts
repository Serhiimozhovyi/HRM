import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { Observable, Subject, catchError, debounceTime, map, of, switchMap } from 'rxjs';
import { UiButton, UiEmptyState, UiFormField } from 'ui';
import { AdminDepartment, ListProblem, PagedList, PickOption } from './admin-common';

/** Чому списку немає: функцію вимкнено, немає доступу до всієї компанії або збій (з кнопкою повтору). */
@Component({
  selector: 'app-admin-problem',
  imports: [TranslocoPipe, UiButton, UiEmptyState],
  template: `
    <ui-empty-state [icon]="kind() === 'error' ? 'alert' : 'info'" [title]="'devAdmin.problem.' + kind() | transloco"
                    [description]="'devAdmin.problem.' + kind() + 'Text' | transloco" [attr.data-test]="'problem-' + kind()">
      @if (kind() === 'error') { <button uiButton type="button" (click)="list().load()" data-test="retry">{{ 'devAdmin.retry' | transloco }}</button> }
    </ui-empty-state>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AdminProblem {
  readonly kind = input.required<ListProblem>();
  readonly list = input.required<Pick<PagedList<unknown>, 'load'>>();
}

/**
 * Вибір одного запису пошуком (курс, програма, людина). Обране показує назвою з кнопкою «Змінити»; для списку кількох людей
 * `value` лишають порожнім, а вибране збирає сторінка.
 */
@Component({
  selector: 'app-admin-pick',
  imports: [TranslocoPipe, UiButton, UiFormField],
  template: `
    <ui-form-field #f [label]="label()" [required]="required()" [hint]="hint()" [error]="error()">
      @if (value(); as v) {
        <div class="chosen"><span data-test="picked">{{ v.label }}</span>
          @if (!locked()) { <button uiButton variant="ghost" size="sm" type="button" (click)="picked.emit(null)" data-test="pick-clear">{{ 'devAdmin.pick.change' | transloco }}</button> }
        </div>
      } @else {
        <input [id]="f.controlId" type="search" autocomplete="off" [value]="text()" [placeholder]="(min() > 0 ? 'devAdmin.pick.person' : 'devAdmin.pick.title') | transloco"
               (focus)="start()" (input)="type($any($event.target).value)" data-test="pick-input" />
        @if (failed()) { <span class="err" role="alert" data-test="pick-failed">{{ (min() > 0 ? 'devAdmin.pick.peopleOff' : 'devAdmin.pick.failed') | transloco }}</span> }
        @else if (hits().length) {
          <ul>
            @for (h of hits(); track h.id) {
              <li><button type="button" (click)="choose(h)" data-test="pick-option">{{ h.label }}@if (h.hint) { <span class="ui-mute">{{ h.hint }}</span> }</button></li>
            }
          </ul>
        } @else if (asked()) { <span class="ui-mute small" data-test="pick-none">{{ 'devAdmin.pick.none' | transloco }}</span> }
      }
    </ui-form-field>
  `,
  styles: `
    :host { display: block; }
    .chosen { display: flex; align-items: center; gap: 8px; min-height: 34px; font-size: 13px; }
    ul { list-style: none; margin: 0; padding: 4px; border: 1px solid var(--ui-line); border-radius: 7px; max-height: 200px; overflow: auto; }
    ul button { width: 100%; text-align: left; border: 0; background: none; padding: 6px 8px; border-radius: 6px; cursor: pointer; font: 13px var(--ui-sans); color: inherit; display: flex; gap: 8px; }
    ul button:hover { background: var(--ui-hover); }
    .small { font-size: 12px; } .err { font-size: 12px; color: var(--ui-bad); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AdminPick {
  readonly label = input.required<string>();
  readonly hint = input('');
  readonly error = input('');
  readonly required = input(false);
  readonly locked = input(false);
  /** Скільки літер потрібно до пошуку: 0 — перелік показуємо одразу (курси), 3 — люди. */
  readonly min = input(0);
  readonly search = input.required<(q: string) => Observable<PickOption[]>>();
  readonly value = input<PickOption | null>(null);
  readonly picked = output<PickOption | null>();

  protected readonly text = signal('');
  protected readonly hits = signal<PickOption[]>([]);
  protected readonly asked = signal(false);
  protected readonly failed = signal(false);
  private readonly query = new Subject<string>();

  constructor() {
    const sub = this.query.pipe(
      debounceTime(250),
      switchMap((q) => (q.length < this.min()
        ? of({ list: [] as PickOption[], asked: false, failed: false })
        : this.search()(q).pipe(map((list) => ({ list, asked: true, failed: false })), catchError(() => of({ list: [], asked: false, failed: true }))))),
    ).subscribe((r) => { this.hits.set(r.list); this.asked.set(r.asked); this.failed.set(r.failed); });
    inject(DestroyRef).onDestroy(() => sub.unsubscribe());
  }

  protected start(): void { if (this.min() === 0 && !this.asked()) this.query.next(this.text().trim()); }
  protected type(v: string): void { this.text.set(v); this.query.next(v.trim()); }

  protected choose(o: PickOption): void {
    this.text.set('');
    this.hits.set([]);
    this.asked.set(false);
    this.picked.emit(o);
  }
}

/** Перелік із прапорцями й пошуком: підрозділи (з відступом за рівнем) або посади. */
@Component({
  selector: 'app-admin-checks',
  imports: [TranslocoPipe],
  template: `
    <fieldset>
      <legend>{{ label() }}@if (selected().length) { <span class="ui-mute"> · {{ 'devAdmin.pick.chosen' | transloco: { n: selected().length } }}</span> }</legend>
      @if (hint()) { <p>{{ hint() }}</p> }
      @if (items().length > 8) {
        <input type="search" [value]="q()" [placeholder]="'devAdmin.pick.title' | transloco" [attr.aria-label]="label() + ': ' + ('devAdmin.pick.title' | transloco)" (input)="q.set($any($event.target).value)" />
      }
      <div class="list">
        @for (d of shown(); track d.id) {
          <label [style.padding-left.px]="q() ? 0 : 16 * d.depth"><input type="checkbox" [checked]="has(d.id)" (change)="toggle(d.id)" [attr.data-id]="d.id" /> {{ d.name }}</label>
        } @empty { <span class="ui-mute">{{ 'devAdmin.pick.none' | transloco }}</span> }
      </div>
    </fieldset>
  `,
  styles: `
    fieldset { border: 0; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 6px; }
    legend { font-size: 12px; font-weight: 500; color: var(--ui-ink-2); padding: 0 0 5px; }
    p { font-size: 12px; color: var(--ui-mute); }
    .list { display: flex; flex-direction: column; gap: 4px; max-height: 200px; overflow: auto; border: 1px solid var(--ui-line); border-radius: 7px; padding: 8px 10px; font-size: 13px; }
    label { display: flex; gap: 8px; align-items: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AdminChecks {
  readonly label = input.required<string>();
  readonly hint = input('');
  readonly items = input.required<readonly AdminDepartment[]>();
  readonly selected = input.required<readonly string[]>();
  readonly selectedChange = output<string[]>();
  protected readonly q = signal('');
  protected readonly shown = computed(() => {
    const q = this.q().trim().toLocaleLowerCase('uk');
    return q ? this.items().filter((d) => d.name.toLocaleLowerCase('uk').includes(q)) : this.items();
  });
  protected has(id: string): boolean { return this.selected().includes(id); }
  protected toggle(id: string): void { this.selectedChange.emit(this.has(id) ? this.selected().filter((x) => x !== id) : [...this.selected(), id]); }
}
