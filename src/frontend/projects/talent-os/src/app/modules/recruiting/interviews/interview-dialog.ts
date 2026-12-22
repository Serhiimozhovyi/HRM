import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { InterviewDto, InterviewOptionsDto, InterviewSlotDto, RecruitingService } from 'api';
import { UiButton, UiDrawer, UiFormField, UiToastService } from 'ui';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { addDays, byDay, dayLabel, kyivDay, kyivRange, kyivTime } from './interview-time';

const DAYS = 7;

/** Призначити або перенести співбесіду (БВ-14): учасники → спільні вільні слоти → формат і місце. */
@Component({
  selector: 'app-interview-dialog',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDrawer, UiButton, UiFormField],
  template: `
    <ui-drawer [title]="(interview() ? 'interviews.moveTitle' : 'interviews.planTitle') | transloco" [subtitle]="candidateName()" (closed)="closed.emit()">
      <form class="form" [formGroup]="form" (ngSubmit)="save(false)" id="interview-form" novalidate>
        <div class="two">
          <ui-form-field #k [label]="'interviews.kindLabel' | transloco">
            <select [id]="k.controlId" formControlName="kind" data-test="kind">
              @for (x of kinds; track x) { <option [value]="x">{{ 'interviews.kind.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #m [label]="'interviews.duration' | transloco">
            <select [id]="m.controlId" formControlName="minutes" (change)="loadSlots()" data-test="minutes">
              @for (x of durations; track x) { <option [ngValue]="x">{{ 'interviews.minutes' | transloco: { n: x } }}</option> }
            </select>
          </ui-form-field>
        </div>

        <fieldset data-test="people">
          <legend>{{ 'interviews.participants' | transloco }}</legend>
          @for (p of shown(); track p.userId) {
            <label class="check"><input type="checkbox" [checked]="chosen().has(p.userId)" (change)="toggle(p.userId)" />
              {{ p.name }}@if (p.suggested) { <span class="ui-mute">{{ 'interviews.suggested' | transloco }}</span> }</label>
          }
          @if (hiddenPeople() > 0) {
            <button uiButton variant="ghost" type="button" (click)="allPeople.set(true)" data-test="more-people">{{ 'interviews.morePeople' | transloco: { n: hiddenPeople() } }}</button>
          }
          @if (submitted() && chosen().size === 0) { <p class="error" role="alert">{{ 'interviews.needPeople' | transloco }}</p> }
        </fieldset>

        <fieldset data-test="slots">
          <legend>{{ 'interviews.freeTime' | transloco }}</legend>
          <div class="weeknav">
            <button uiButton variant="ghost" type="button" [disabled]="from() <= today" (click)="shift(-1)">{{ 'interviews.earlier' | transloco }}</button>
            <span class="ui-mono">{{ label(from()) }} – {{ label(last()) }}</span>
            <button uiButton variant="ghost" type="button" (click)="shift(1)">{{ 'interviews.later' | transloco }}</button>
            <button uiButton variant="ghost" type="button" [disabled]="days().length === 0" (click)="copySlots()" data-test="copy-slots">{{ 'interviews.copySlots' | transloco }}</button>
          </div>
          @for (d of days(); track d.day) {
            <div class="day"><span class="name">{{ label(d.day) }}</span>
              <div class="slots">
                @for (s of d.items; track s.startsAt) {
                  <button type="button" class="slot ui-mono" [attr.aria-pressed]="slot()?.startsAt === s.startsAt" (click)="slot.set(s)">{{ time(s.startsAt) }}</button>
                }
              </div>
            </div>
          } @empty { <p class="ui-mute">{{ (loading() ? 'app.loading' : 'interviews.noSlots') | transloco }}</p> }
          <p class="ui-mute note" data-test="slots-hint">{{ slotsHint() | transloco }}</p>
          @if (unknownCalendars(); as names) { <p class="ui-mute note" data-test="calendar-unknown">{{ 'interviews.calendarUnknown' | transloco: { names } }}</p> }
          @if (submitted() && !slot()) { <p class="error" role="alert">{{ 'interviews.needSlot' | transloco }}</p> }
        </fieldset>

        <ui-form-field #f [label]="'interviews.formatLabel' | transloco">
          <select [id]="f.controlId" formControlName="format" data-test="format">
            @for (x of formats; track x) { <option [value]="x">{{ 'interviews.format.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (form.controls.format.value !== 'phone') {
          <ui-form-field #pl [label]="'interviews.place.' + form.controls.format.value | transloco" [required]="form.controls.format.value === 'office'"
            [hint]="form.controls.format.value === 'online' ? ((options()?.calendarOn ? 'interviews.placeHintOutlook' : 'interviews.placeHint') | transloco) : ''"
            [error]="submitted() && placeMissing() ? ('interviews.needPlace' | transloco) : ''">
            <input [id]="pl.controlId" type="text" maxlength="500" formControlName="place" data-test="place" />
          </ui-form-field>
        }
        <ui-form-field #n [label]="'interviews.note' | transloco" [hint]="'interviews.noteHint' | transloco">
          <textarea [id]="n.controlId" rows="2" maxlength="2000" formControlName="note"></textarea>
        </ui-form-field>
        <label class="check"><input type="checkbox" formControlName="notifyCandidate" />{{ 'interviews.notifyCandidate' | transloco }}</label>
        @if (form.controls.notifyCandidate.value && letterProblem(); as p) { <p class="ui-mute note" data-test="letter-problem">{{ p | transloco }}</p> }
        @if (conflict(); as c) {
          <div class="conflict" role="alert" data-test="conflict"><p>{{ c }}</p>
            <button uiButton type="button" [disabled]="saving()" (click)="save(true)" data-test="force">{{ 'interviews.planAnyway' | transloco }}</button></div>
        }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="interview-form" [disabled]="saving()" data-test="save">
          {{ slot() ? ('interviews.saveAt' | transloco: { at: label(day(slot()!.startsAt)) + ', ' + range(slot()!) }) : ('interviews.save' | transloco) }}
        </button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: `
    .form { display: flex; flex-direction: column; gap: 16px; }
    .two { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
    fieldset { border: 0; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 6px; align-items: flex-start; }
    legend { font-size: 13px; font-weight: 600; padding: 0 0 6px; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .weeknav, .row { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .day { display: grid; grid-template-columns: 84px 1fr; gap: 8px; font-size: 13px; width: 100%; }
    .name { padding-top: 5px; color: var(--ui-mute); }
    .slots { display: flex; flex-wrap: wrap; gap: 4px; }
    .slot { border: 1px solid var(--ui-line); background: var(--ui-bg); color: inherit; border-radius: var(--ui-r); padding: 4px 8px; font-size: 12px; cursor: pointer; }
    .slot:hover { background: var(--ui-hover); }
    .slot[aria-pressed='true'] { background: var(--ui-acc); border-color: var(--ui-acc); color: var(--ui-on-acc); }
    .note { font-size: 12px; margin: 0; }
    .error { color: var(--ui-bad); font-size: 13px; margin: 0; }
    .conflict { border: 1px solid var(--ui-warn); border-radius: var(--ui-r-2); padding: 10px 12px; font-size: 13px; }
    .conflict p { margin: 0 0 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class InterviewDialog implements OnInit {
  readonly applicationId = input.required<string>();
  readonly candidateName = input('');
  /** Співбесіда, яку переносять; порожньо — нова. */
  readonly interview = input<InterviewDto | null>(null);
  readonly closed = output<void>();
  readonly saved = output<InterviewDto>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly kinds = ['hr', 'manager', 'final'];
  protected readonly formats = ['online', 'office', 'phone'];
  protected readonly durations = [30, 45, 60, 90, 120];
  protected readonly today = kyivDay(new Date());

  protected readonly form = new FormGroup({
    kind: new FormControl('hr', { nonNullable: true }),
    minutes: new FormControl(60, { nonNullable: true }),
    format: new FormControl('online', { nonNullable: true }),
    place: new FormControl('', { nonNullable: true, validators: [Validators.maxLength(500)] }),
    note: new FormControl('', { nonNullable: true, validators: [Validators.maxLength(2000)] }),
    notifyCandidate: new FormControl(true, { nonNullable: true }),
  });
  protected readonly options = signal<InterviewOptionsDto | null>(null);
  protected readonly chosen = signal<ReadonlySet<string>>(new Set());
  protected readonly allPeople = signal(false);
  protected readonly slot = signal<InterviewSlotDto | null>(null);
  protected readonly from = signal(this.today);
  protected readonly last = computed(() => addDays(this.from(), DAYS - 1));
  protected readonly days = computed(() => byDay(this.options()?.slots ?? []));
  protected readonly loading = signal(false);
  protected readonly saving = signal(false);
  protected readonly submitted = signal(false);
  protected readonly conflict = signal<string | null>(null);
  private request = 0;

  protected readonly shown = computed(() =>
    (this.options()?.people ?? []).filter((p) => this.allPeople() || p.suggested || this.chosen().has(p.userId)));
  protected readonly hiddenPeople = computed(() => (this.options()?.people.length ?? 0) - this.shown().length);
  protected readonly slotsHint = computed(() => {
    const o = this.options();
    return !o?.calendarOn ? 'interviews.slotsHint' : o.calendarUnavailable ? 'interviews.slotsHintOutlookDown' : 'interviews.slotsHintOutlook';
  });
  protected readonly unknownCalendars = computed(() => (this.options()?.calendarUnknown ?? []).join(', '));
  protected readonly letterProblem = computed(() => {
    const o = this.options();
    return !o ? null : !o.candidateHasEmail ? 'interviews.noEmail' : !o.lettersEnabled ? 'interviews.lettersOff' : null;
  });

  protected readonly label = dayLabel;
  protected readonly time = kyivTime;
  protected readonly day = kyivDay;
  protected readonly range = (s: InterviewSlotDto) => kyivRange(s.startsAt, s.endsAt);

  ngOnInit(): void {
    const i = this.interview();
    if (i) {
      const minutes = Math.round((Date.parse(i.endsAt) - Date.parse(i.startsAt)) / 60_000);
      if (!this.durations.includes(minutes)) this.durations.push(minutes);
      this.form.setValue({ kind: i.kind, minutes, format: i.format, place: i.place ?? '', note: i.note ?? '', notifyCandidate: i.notifyCandidate });
      this.chosen.set(new Set(i.participants.map((p) => p.userId)));
      this.slot.set({ startsAt: i.startsAt, endsAt: i.endsAt });
      if (kyivDay(i.startsAt) > this.today) this.from.set(kyivDay(i.startsAt));
    }
    this.loadSlots(!i);
  }

  protected toggle(id: string): void {
    this.chosen.update((s) => { const next = new Set(s); if (!next.delete(id)) next.add(id); return next; });
    this.loadSlots();
  }

  protected shift(weeks: number): void {
    const next = addDays(this.from(), weeks * DAYS);
    this.from.set(next < this.today ? this.today : next);
    this.loadSlots();
  }

  /** `initial` — перше відкриття нової співбесіди: учасників пропонує сервер. */
  protected loadSlots(initial = false): void {
    const request = ++this.request;
    this.loading.set(true);
    this.conflict.set(null);
    const minutes = this.form.controls.minutes.value;
    const chosen = [...this.chosen()];
    this.api.getInterviewOptions({
      id: this.applicationId(), from: this.from(), days: DAYS, minutes, except: this.interview()?.id, ...(chosen.length ? { participantIds: chosen } : {}),
    }).subscribe({
      next: (o) => {
        if (request !== this.request) return;
        this.options.set(o);
        if (initial) this.chosen.set(new Set(o.people.filter((p) => p.suggested).map((p) => p.userId)));
        // Обраний час лишається, якщо він і далі вільний на нову тривалість; час співбесіди, яку переносять, лишається завжди.
        const current = this.slot();
        if (current) {
          const kept = o.slots.find((s) => s.startsAt === current.startsAt);
          const outside = kyivDay(current.startsAt) < this.from() || kyivDay(current.startsAt) > this.last();
          this.slot.set(kept ?? (outside || this.isOwnTime(current) ? this.resized(current, minutes) : null));
        }
        this.loading.set(false);
      },
      error: () => { if (request === this.request) this.loading.set(false); },
    });
  }

  private isOwnTime(s: InterviewSlotDto): boolean { return this.interview()?.startsAt === s.startsAt; }
  private resized(s: InterviewSlotDto, minutes: number): InterviewSlotDto {
    return { startsAt: s.startsAt, endsAt: new Date(Date.parse(s.startsAt) + minutes * 60_000).toISOString() };
  }

  protected placeMissing(): boolean {
    return this.form.controls.format.value === 'office' && !this.form.controls.place.value.trim();
  }

  protected copySlots(): void {
    const text = this.days().map((d) => `${dayLabel(d.day)}: ${d.items.map((s) => kyivTime(s.startsAt)).join(', ')}`).join('\n');
    void navigator.clipboard.writeText(text).then(() => this.toast.success(this.i18n.translate('interviews.copied')));
  }

  protected save(force: boolean): void {
    this.submitted.set(true);
    const slot = this.slot();
    if (!slot || this.chosen().size === 0 || this.placeMissing() || this.form.invalid || this.saving()) return;
    const v = this.form.getRawValue();
    const body = {
      kind: v.kind, format: v.format, place: v.format === 'phone' ? null : v.place.trim() || null, note: v.note.trim() || null,
      startsAt: slot.startsAt, endsAt: slot.endsAt, participantIds: [...this.chosen()], notifyCandidate: v.notifyCandidate, ignoreConflicts: force,
    };
    const quiet = new HttpContext().set(SILENT_ERRORS, true);
    const current = this.interview();
    this.saving.set(true);
    const call = current ? this.api.moveInterview({ id: current.id, body }, quiet) : this.api.planInterview({ id: this.applicationId(), body }, quiet);
    call.subscribe({
      next: (i) => {
        this.toast.success(this.i18n.translate(current ? 'interviews.moved' : 'interviews.planned'));
        this.saved.emit(i);
      },
      error: (e: HttpErrorResponse) => {
        this.saving.set(false);
        const problem = e.error as { code?: string; title?: string; detail?: string } | null;
        const text = problem?.title ?? problem?.detail ?? this.i18n.translate('interviews.failed');
        // Зайнятий час — не помилка форми: пояснюємо й даємо призначити свідомо.
        if (problem?.code === 'interview_conflict') this.conflict.set(text ?? ''); else this.toast.error(text ?? '');
      },
    });
  }
}
