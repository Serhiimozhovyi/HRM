import { ChangeDetectionStrategy, Component, ElementRef, Injector, OnDestroy, afterNextRender, computed, inject, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrEventCardDto, HrEventCreateBody, HrEventPersonDto, HrEventsService, OrgService, StaffingUnitDto } from 'api';
import { Subject, Subscription, catchError, debounceTime, distinctUntilChanged, map, of, switchMap } from 'rxjs';
import { UiButton, UiDrawer, UiFormField, UiDateInput } from 'ui';
import { EVENT_STYLES, KINDS, errorText, newKey, problemCode, quiet } from './hr-events-common';

type Field = 'kind' | 'person' | 'date' | 'target' | null;

/**
 * Ручна кадрова подія (`/hr-events/new`, лише `.handle`). Перевірку дубля (особа + вид + дата ±30 днів) робить сервер: 409
 * `hr_event_duplicate` → «Знайдено схожу подію» (посилання на неї API не віддає) → «Все одно створити» (`force`). Ключ ідемпотентності
 * змінюється разом із даними форми. Пошук особи й підрозділу — за тим самим дозволом і в його області (Q-230). Ідентифікатор вводять лише тоді,
 * коли пошук не допоміг (новий працівник ще без призначення в області). Після створення журнал скидає фільтри й відкриває нову подію.
 */
@Component({
  selector: 'app-event-create',
  imports: [UiDateInput, TranslocoPipe, UiDrawer, UiButton, UiFormField],
  template: `
    <ui-drawer [title]="'hrEvents.create.title' | transloco" [subtitle]="'hrEvents.create.subtitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()" data-test="create-panel">
      @if (duplicate()) {
        <div class="notice warn" role="alert" tabindex="-1" data-focus="duplicate" data-test="duplicate">
          <b>{{ 'hrEvents.create.duplicateTitle' | transloco }}</b>{{ 'hrEvents.create.duplicateText' | transloco }}
          <button uiButton size="sm" type="button" [disabled]="busy()" (click)="submit(true)" data-test="force">{{ 'hrEvents.create.force' | transloco }}</button>
        </div>
      }
      <form class="stack" (submit)="$event.preventDefault(); submit(false)" novalidate data-test="create-form">
        <ui-form-field #k [label]="'hrEvents.create.kind' | transloco" [required]="true">
          <select [id]="k.controlId" (change)="setKind($any($event.target).value)" data-test="create-kind">
            @for (x of kinds; track x) { <option [value]="x" [selected]="x === kind()">{{ 'hrEvents.kind.' + x | transloco }}</option> }
          </select>
        </ui-form-field>

        <fieldset>
          <legend>{{ 'hrEvents.create.personGroup' | transloco }}</legend>
          @if (person(); as p) {
            <div class="row" role="group" [attr.aria-label]="'hrEvents.create.personGroup' | transloco" [attr.aria-describedby]="fieldError() === 'person' ? 'person-error' : null" data-test="person-chosen"><span><b>{{ p.fullName }}</b> <span class="mute small">{{ place(p) }}</span></span>
              <button uiButton variant="ghost" size="sm" type="button" (click)="resetPerson()" data-test="person-change">{{ 'hrEvents.create.change' | transloco }}</button></div>
            @if (fieldError() === 'person') { <p class="err" id="person-error" role="alert" data-test="person-error">{{ error() }}</p> }
          } @else if (manual()) {
            <p class="small" data-test="manual-hint">{{ 'hrEvents.create.manualHint' | transloco }}
              <button uiButton variant="ghost" size="sm" type="button" (click)="setManual(false)" data-test="manual-off">{{ 'hrEvents.create.manualOff' | transloco }}</button></p>
            <ui-form-field #pi [label]="'hrEvents.create.personId' | transloco" [required]="true" [error]="fieldError() === 'person' ? error() : ''">
              <input [id]="pi.controlId" type="text" autocomplete="off" (input)="manualPerson.set($any($event.target).value.trim()); touch()" [attr.aria-invalid]="fieldError() === 'person' ? 'true' : null"
                     [attr.aria-describedby]="fieldError() === 'person' ? pi.controlId + '-error' : null" data-test="person-id" />
            </ui-form-field>
            @if (needsEmployment()) {
              <ui-form-field #ei [label]="'hrEvents.create.employmentId' | transloco" [required]="true">
                <input [id]="ei.controlId" type="text" autocomplete="off" (input)="manualEmployment.set($any($event.target).value.trim()); touch()" data-test="employment-id" />
              </ui-form-field>
            }
          } @else {
            <ui-form-field #ps [label]="'hrEvents.create.search' | transloco" [required]="true" [error]="fieldError() === 'person' ? error() : ''">
              <input [id]="ps.controlId" type="search" autocomplete="off" (input)="query$.next($any($event.target).value)" [attr.aria-invalid]="fieldError() === 'person' ? 'true' : null"
                     [attr.aria-describedby]="fieldError() === 'person' ? ps.controlId + '-error' : null" data-test="person-search" />
            </ui-form-field>
            @if (hits().length) {
              <ul class="results" data-test="person-results">
                @for (h of hits(); track h.personId) {
                  <li><button type="button" (click)="pick(h)" [disabled]="needsEmployment() && !h.employmentId" data-test="person-option">
                    <strong>{{ h.fullName }}</strong> <span class="mute small">{{ place(h) }}</span></button></li>
                }
              </ul>
            } @else if (searchFailed()) { <span class="err" role="alert" data-test="search-failed">{{ 'hrEvents.create.searchFailed' | transloco }}</span> }
            @else if (asked() && !searching()) {
              <p class="mute small" data-test="person-none">{{ 'hrEvents.create.none' | transloco }}
                <button uiButton variant="ghost" size="sm" type="button" (click)="setManual(true)" data-test="manual-on">{{ 'hrEvents.create.manualOn' | transloco }}</button></p>
            }
          }
        </fieldset>

        <ui-form-field #d [label]="'hrEvents.create.date' | transloco" [required]="true" [error]="fieldError() === 'date' ? error() : ''">
          <ui-date-input [inputId]="d.controlId" [value]="date()" (valueChange)="date.set($event); touch()" [invalid]="fieldError() === 'date'"
                 [describedBy]="fieldError() === 'date' ? d.controlId + '-error' : null" data-test="create-date" />
        </ui-form-field>

        @if (needsTarget()) {
          <fieldset>
            <legend>{{ 'hrEvents.create.targetGroup' | transloco }}</legend>
            @if (departments().length) {
              <ui-form-field #td [label]="'hrEvents.create.targetDepartment' | transloco" [required]="true" [error]="fieldError() === 'target' ? error() : ''">
                <select [id]="td.controlId" (change)="setTarget($any($event.target).value)" [attr.aria-invalid]="fieldError() === 'target' ? 'true' : null"
                        [attr.aria-describedby]="fieldError() === 'target' ? td.controlId + '-error' : null" data-test="create-target">
                  <option value="">{{ 'hrEvents.create.choose' | transloco }}</option>
                  @for (x of departments(); track x.id) { <option [value]="x.id" [selected]="x.id === target()">{{ x.name }}</option> }
                </select>
              </ui-form-field>
            } @else {
              <ui-form-field #tt [label]="'hrEvents.create.targetDepartmentId' | transloco" [required]="true" [error]="fieldError() === 'target' ? error() : ''">
                <input [id]="tt.controlId" type="text" (input)="setTarget($any($event.target).value.trim())" data-test="create-target-id" />
              </ui-form-field>
            }
            @if (units().length) {
              <ui-form-field #su [label]="'hrEvents.create.unit' | transloco">
                <select [id]="su.controlId" (change)="unit.set($any($event.target).value); touch()" data-test="create-unit">
                  <option value="">{{ 'hrEvents.create.noUnit' | transloco }}</option>
                  @for (u of units(); track u.id) { <option [value]="u.id">{{ u.positionName }}</option> }
                </select>
              </ui-form-field>
            }
          </fieldset>
        }
        @if (kind() === 'transfer') {
          <ui-form-field #tu [label]="'hrEvents.create.until' | transloco">
            <ui-date-input [inputId]="tu.controlId" [value]="until()" (valueChange)="until.set($event); touch()" data-test="create-until" />
          </ui-form-field>
        }
        <ui-form-field #n [label]="'hrEvents.create.note' | transloco">
          <textarea [id]="n.controlId" rows="3" maxlength="2000" (input)="note.set($any($event.target).value); touch()" data-test="create-note"></textarea>
        </ui-form-field>

        @if (error() && !fieldError()) { <p class="err" id="create-error" role="alert" data-test="create-error">{{ error() }}</p> }
        <div class="row">
          <button uiButton variant="primary" type="submit" [disabled]="busy()" data-test="create-submit" [attr.aria-describedby]="error() && !fieldError() ? 'create-error' : null">{{ 'hrEvents.create.submit' | transloco }}</button>
          <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="create-cancel">{{ 'app.cancel' | transloco }}</button>
        </div>
      </form>
    </ui-drawer>
  `,
  styles: [EVENT_STYLES, `
    .results { list-style: none; margin: 0; padding: 4px; border: 1px solid var(--ui-line); border-radius: 7px; max-height: 180px; overflow: auto; }
    .results button { width: 100%; text-align: left; border: 0; background: none; padding: 6px 8px; border-radius: 6px; cursor: pointer; font: 13px var(--ui-sans); }
    .results button:hover:not(:disabled) { background: var(--ui-bg-3); } .results button:disabled { opacity: .5; cursor: default; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventCreate implements OnDestroy {
  readonly created = output<HrEventCardDto>();
  readonly closed = output<void>();

  private readonly api = inject(HrEventsService);
  private readonly org = inject(OrgService);
  private readonly i18n = inject(TranslocoService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  protected readonly kinds = KINDS;
  protected readonly kind = signal<string>('hire');
  protected readonly person = signal<HrEventPersonDto | null>(null);
  protected readonly manualPerson = signal('');
  protected readonly manualEmployment = signal('');
  protected readonly date = signal('');
  protected readonly target = signal('');
  protected readonly unit = signal('');
  protected readonly until = signal('');
  protected readonly note = signal('');
  protected readonly hits = signal<HrEventPersonDto[]>([]);
  protected readonly asked = signal(false);
  protected readonly searching = signal(false);
  protected readonly searchFailed = signal(false);
  protected readonly manual = signal(false);
  protected readonly departments = signal<readonly { id: string; name: string }[]>([]);
  protected readonly units = signal<StaffingUnitDto[]>([]);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly fieldError = signal<Field>(null);
  protected readonly duplicate = signal(false);
  protected readonly query$ = new Subject<string>();
  private key = newKey();
  /** Ключ «Все одно створити»: один на появу стану «схожа подія» — повтор того самого натискання не створить другу подію. */
  private forceKey: string | null = null;

  protected readonly needsEmployment = computed(() => this.kind() !== 'hire');
  protected readonly needsTarget = computed(() => this.kind() === 'hire' || this.kind() === 'transfer');

  private readonly sub: Subscription = this.query$.pipe(
    debounceTime(250), distinctUntilChanged(),
    switchMap((q) => {
      this.searchFailed.set(false);
      if (q.trim().length < 3) { this.asked.set(false); return of(null); }
      this.searching.set(true);
      return this.api.searchHrEventPeople({ search: q.trim() }, quiet()).pipe(catchError(() => { this.searchFailed.set(true); return of(null); }));
    }),
  ).subscribe((page) => { this.hits.set(page ?? []); this.searching.set(false); this.asked.set(page !== null); });

  constructor() {
    // Переводити можна й за межі своєї області, тож спершу загальний довідник; без права на нього — підрозділи своєї області.
    this.org.listDepartments({}, quiet()).pipe(
      catchError(() => this.api.listHrEventDepartments({}, quiet()).pipe(map((l) => l.map((d) => ({ id: d.id, name: d.path }))))),
      catchError(() => of([])),
    ).subscribe((d) => this.departments.set(d));
  }

  ngOnDestroy(): void { this.sub.unsubscribe(); }

  /** Будь-яка зміна даних — новий ключ ідемпотентності (інше тіло запиту). */
  protected touch(): void { this.key = newKey(); this.forceKey = null; this.duplicate.set(false); if (this.fieldError()) { this.fieldError.set(null); this.error.set(''); } }

  protected setKind(k: string): void {
    this.kind.set(k);
    // Для не-прийому потрібні трудові відносини: особа без них скидається.
    if (k !== 'hire' && this.person() && !this.person()?.employmentId) this.person.set(null);
    this.touch();
  }
  protected place(p: HrEventPersonDto): string { return [p.positionName, p.departmentName].filter(Boolean).join(' · '); }
  protected setManual(on: boolean): void { this.manual.set(on); this.manualPerson.set(''); this.manualEmployment.set(''); this.hits.set([]); this.asked.set(false); this.touch(); }
  protected pick(p: HrEventPersonDto): void { this.person.set(p); this.hits.set([]); this.touch(); }
  protected resetPerson(): void { this.person.set(null); this.asked.set(false); this.touch(); }

  protected setTarget(id: string): void {
    this.target.set(id);
    this.unit.set('');
    this.units.set([]);
    this.touch();
    if (id) this.org.listStaffingUnits({ departmentId: id }, quiet()).pipe(catchError(() => of([] as StaffingUnitDto[]))).subscribe((u) => { if (this.target() === id) this.units.set(u); });
  }

  protected submit(force: boolean): void {
    if (this.busy()) return;
    const personId = this.person()?.personId ?? (this.manualPerson() || null);
    const employmentId = this.person()?.employmentId ?? (this.manualEmployment() || null);
    const miss = !personId || (this.needsEmployment() && !employmentId) ? 'person' : !this.date() ? 'date' : this.needsTarget() && !this.target() ? 'target' : null;
    if (miss) {
      this.fieldError.set(miss);
      this.error.set(this.i18n.translate(`hrEvents.create.missing.${miss}`));
      this.focusSoon('[aria-invalid="true"]');
      return;
    }
    const body: HrEventCreateBody = {
      kind: this.kind(), personId, employmentId: this.needsEmployment() ? employmentId : null, effectiveDate: this.date(),
      targetDepartmentId: this.needsTarget() ? this.target() : null, staffingUnitId: this.needsTarget() && this.unit() ? this.unit() : null, targetPositionId: null,
      temporaryUntil: this.kind() === 'transfer' && this.until() ? this.until() : null, note: this.note().trim() || null, force: force || null,
    };
    const key = force ? (this.forceKey ??= newKey()) : this.key;
    this.busy.set(true);
    this.error.set('');
    this.api.createHrEvent({ 'Idempotency-Key': key, body }, quiet()).subscribe({
      next: (card) => { this.busy.set(false); this.created.emit(card); },
      error: (e) => {
        this.busy.set(false);
        const code = problemCode(e);
        if (code === 'hr_event_duplicate') { this.duplicate.set(true); this.forceKey = newKey(); this.focusSoon('[data-focus="duplicate"]'); return; }
        this.error.set(errorText(e, this.i18n));
        if (code === 'hr_event_person_not_found') this.fieldError.set('person');
        this.focusSoon(this.fieldError() ? '[aria-invalid="true"]' : '#create-error');
      },
    });
  }

  private focusSoon(selector: string): void {
    afterNextRender(() => (this.host.nativeElement.querySelector(selector) as HTMLElement | null)?.focus(), { injector: this.injector });
  }
}
