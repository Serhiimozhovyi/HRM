import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, input, model, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe } from '@jsverse/transloco';
import { DepartmentDto, HrRequestPersonDto, HrRequestsService } from 'api';
import { Subject, catchError, debounceTime, distinctUntilChanged, of, switchMap } from 'rxjs';
import { UiFormField, UiIcon } from 'ui';
import { HR_STYLES, OPTION_KEYS, REQUEST_FIELDS } from './hr-requests-common';

/**
 * Динамічна форма виду запиту: поля беруться з `REQUEST_FIELDS[type]`. Суми й причини позначені як конфіденційні.
 * Значення тримає батьківський екран (`values`); `missing` — ключі полів, які не заповнено після спроби надсилання.
 */
@Component({
  selector: 'app-request-fields',
  imports: [TranslocoPipe, UiFormField, UiIcon],
  template: `
    @for (f of defs(); track f.key) {
      <ui-form-field #ff [label]="'hrRequests.fields.' + f.key | transloco" [required]="!!f.required"
                     [hint]="hintKey(f.key) ? (hintKey(f.key) | transloco) : ''" [error]="missing().includes(f.key) ? ('app.required' | transloco) : ''">
        @switch (f.kind) {
          @case ('textarea') {
            <textarea [id]="ff.controlId" rows="3" [attr.maxlength]="f.max ?? 2000" [value]="str(f.key)" (input)="set(f.key, $any($event.target).value)" [attr.data-test]="'field-' + f.key" [attr.aria-invalid]="missing().includes(f.key) ? 'true' : null" [attr.aria-describedby]="missing().includes(f.key) ? ff.controlId + '-error' : null"></textarea>
          }
          @case ('text') {
            <input [id]="ff.controlId" type="text" [attr.maxlength]="f.max ?? 2000" [value]="str(f.key)" (input)="set(f.key, $any($event.target).value)" [attr.data-test]="'field-' + f.key" [attr.aria-invalid]="missing().includes(f.key) ? 'true' : null" [attr.aria-describedby]="missing().includes(f.key) ? ff.controlId + '-error' : null" />
          }
          @case ('money') {
            <input [id]="ff.controlId" type="number" min="0" step="0.01" inputmode="decimal" [value]="str(f.key)" (input)="setNumber(f.key, $any($event.target).value)" [attr.data-test]="'field-' + f.key" [attr.aria-invalid]="missing().includes(f.key) ? 'true' : null" [attr.aria-describedby]="missing().includes(f.key) ? ff.controlId + '-error' : null" />
          }
          @case ('percent') {
            <input [id]="ff.controlId" type="number" min="0" max="100" step="0.01" inputmode="decimal" [value]="str(f.key)" (input)="setNumber(f.key, $any($event.target).value)" [attr.data-test]="'field-' + f.key" [attr.aria-invalid]="missing().includes(f.key) ? 'true' : null" [attr.aria-describedby]="missing().includes(f.key) ? ff.controlId + '-error' : null" />
          }
          @case ('date') {
            <input [id]="ff.controlId" type="date" [value]="str(f.key)" (input)="set(f.key, $any($event.target).value)" [attr.data-test]="'field-' + f.key" [attr.aria-invalid]="missing().includes(f.key) ? 'true' : null" [attr.aria-describedby]="missing().includes(f.key) ? ff.controlId + '-error' : null" />
          }
          @case ('select') {
            <select [id]="ff.controlId" (change)="set(f.key, $any($event.target).value)" [attr.data-test]="'field-' + f.key" [attr.aria-invalid]="missing().includes(f.key) ? 'true' : null" [attr.aria-describedby]="missing().includes(f.key) ? ff.controlId + '-error' : null">
              <option value="" [selected]="!str(f.key)">—</option>
              @for (o of f.options; track o) { <option [value]="o" [selected]="str(f.key) === o">{{ 'hrRequests.options.' + optionKey(f.key) + '.' + o | transloco }}</option> }
            </select>
          }
          @case ('department') {
            <select [id]="ff.controlId" (change)="set(f.key, $any($event.target).value)" [attr.data-test]="'field-' + f.key" [attr.aria-invalid]="missing().includes(f.key) ? 'true' : null" [attr.aria-describedby]="missing().includes(f.key) ? ff.controlId + '-error' : null">
              <option value="" [selected]="!str(f.key)">—</option>
              @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="str(f.key) === d.id">{{ d.name }}</option> }
            </select>
          }
          @case ('person') {
            @if (str(f.key)) {
              <div class="row" data-test="mentor-chosen">
                <strong data-test="mentor-name">{{ personLabel(f.key) || ('hrRequests.card.personChosen' | transloco) }}</strong>
                <button type="button" class="link" (click)="clearPerson(f.key)" data-test="mentor-change">{{ 'hrRequests.form.change' | transloco }}</button>
              </div>
            } @else {
              <input [id]="ff.controlId" type="search" autocomplete="off" (input)="query$.next($any($event.target).value)" [attr.placeholder]="'hrRequests.form.searchPerson' | transloco" data-test="mentor-search" />
              @if (hits().length) {
                <ul class="results" data-test="mentor-results">
                  @for (h of hits(); track h.personId) {
                    <li><button type="button" (click)="pickPerson(f.key, h)" data-test="mentor-option"><strong>{{ h.fullName }}</strong><span class="mute"> {{ h.positionName }} · {{ h.departmentName }}</span></button></li>
                  }
                </ul>
              }
            }
          }
        }
      </ui-form-field>
      @if (f.sensitive) { <span class="sens" data-test="sensitive-hint"><ui-icon name="shield" [size]="12" /> {{ 'hrRequests.form.sensitive' | transloco }}</span> }
    }
  `,
  styles: `${HR_STYLES}
    :host { display: flex; flex-direction: column; gap: 4px; }
    .sens { font-size: 11px; color: var(--ui-mute); display: flex; gap: 4px; align-items: center; margin: -2px 0 8px; }
    .results { list-style: none; margin: 0; padding: 4px; border: 1px solid var(--ui-line); border-radius: 7px; background: var(--ui-bg); max-height: 200px; overflow: auto; }
    .results button { width: 100%; text-align: left; border: 0; background: none; padding: 6px 8px; border-radius: 6px; cursor: pointer; font: 13px var(--ui-sans); }
    .results button:hover { background: var(--ui-bg-3); }
    .link { border: 0; background: none; color: var(--ui-acc); cursor: pointer; font: 12px var(--ui-sans); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequestFields {
  readonly type = input.required<string>();
  readonly values = model<Record<string, unknown>>({});
  readonly departments = input<readonly DepartmentDto[]>([]);
  readonly missing = input<readonly string[]>([]);
  /** Імена вже обраних працівників (з картки чернетки), ключ — поле форми. */
  readonly personNames = input<Readonly<Record<string, string>>>({});

  private readonly api = inject(HrRequestsService);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly defs = computed(() => REQUEST_FIELDS[this.type()] ?? []);
  protected readonly query$ = new Subject<string>();
  protected readonly hits = signal<HrRequestPersonDto[]>([]);
  private readonly picked = signal<Record<string, string>>({});
  protected personLabel(key: string): string { return this.picked()[key] ?? this.personNames()[key] ?? ''; }

  constructor() {
    this.query$.pipe(
      debounceTime(250), distinctUntilChanged(),
      switchMap((q) => (q.trim().length < 2 ? of(null) : this.api.listHrRequestPeople({ search: q.trim() }).pipe(catchError(() => of(null))))),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((page) => this.hits.set(page?.items ?? []));
  }

  protected optionKey = (field: string): string => OPTION_KEYS[field] ?? field;
  protected hintKey(key: string): string { return key === 'amount' || key === 'percent' ? 'hrRequests.hints.amountOrPercent' : ''; }

  protected str(key: string): string {
    const v = this.values()[key];
    return v === undefined || v === null ? '' : String(v);
  }

  protected set(key: string, value: string): void { this.values.update((v) => ({ ...v, [key]: value })); }

  protected setNumber(key: string, raw: string): void {
    const n = raw === '' ? null : Number(raw);
    this.values.update((v) => ({ ...v, [key]: n === null || Number.isNaN(n) ? null : n }));
  }

  protected pickPerson(key: string, p: HrRequestPersonDto): void {
    this.picked.update((m) => ({ ...m, [key]: p.fullName }));
    this.hits.set([]);
    this.set(key, p.personId);
  }

  protected clearPerson(key: string): void {
    this.picked.update((m) => ({ ...m, [key]: '' }));
    this.set(key, '');
  }
}
