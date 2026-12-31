import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import {
  DevelopmentService, LearningEventDepartmentDto, LearningEventDto, LearningEventRescheduleDto, LearningEventFillDto, LearningEventParticipantDto, LearningEventParticipantsBody, LearningEventPersonHitDto,
  LearningNeedCalcDto, LearningTrainingTypeDto,
} from 'api';
import { UiButton, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService, UiDateInput, UiTimeInput } from 'ui';
import { EventChange, EventChangeForm } from './event-change';
import { kyivDate, kyivDay, kyivIso, kyivTime } from './kyiv-time';
import { AuthService } from '../../core/auth/auth.service';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { EventRating } from './event-rating';
import { DevelopmentNav } from './development-nav';
import { DevErrors, problemOf, quiet } from './team/dev-common';

const pad = (n: number) => String(n).padStart(2, '0');

/** Тижні місяця (пн–нд) з датами `YYYY-MM-DD`; дні сусідніх місяців — null. */
export function monthGrid(year: number, month: number): (string | null)[][] {
  const first = new Date(Date.UTC(year, month - 1, 1));
  const days = new Date(Date.UTC(year, month, 0)).getUTCDate();
  const lead = (first.getUTCDay() + 6) % 7;
  const cells: (string | null)[] = [...Array(lead).fill(null), ...Array.from({ length: days }, (_, i) => `${year}-${pad(month)}-${pad(i + 1)}`)];
  while (cells.length % 7) cells.push(null);
  return Array.from({ length: cells.length / 7 }, (_, i) => cells.slice(i * 7, i * 7 + 7));
}

/** Тиждень (пн–нд), до якого належить день. */
export function weekOf(day: string): string[] {
  const t = Date.parse(`${day}T00:00:00Z`);
  const monday = t - ((new Date(t).getUTCDay() + 6) % 7) * 86_400_000;
  return Array.from({ length: 7 }, (_, i) => new Date(monday + i * 86_400_000).toISOString().slice(0, 10));
}

interface Draft {
  id: string | null; version: number | string | null; courseId: string; title: string; day: string; from: string; to: string; duration: string;
  location: string; link: string; responsibleId: string; responsibleName: string; capacity: number; enterpriseId: string; datesLocked: boolean;
}

/**
 * «Заходи» (ТЗ 8, PR 3): календар місяця й список навчальних груп; створення й зміна (`development.events.manage`), картка з наповненням за підрозділами,
 * учасниками й записом — з піддерева оргструктури, окремих людей або потреби року. Керівник (`development.events.fact`) записує людей свого піддерева
 * в межах вільних місць (Q-293). Поіменні списки сервер віддає лише в області й пише в журнал доступу.
 */
@Component({
  selector: 'app-training-events',
  imports: [DevelopmentNav, UiDateInput, UiTimeInput, TranslocoPipe, RouterLink, UiPageHeader, UiEmptyState, UiDialog, UiDrawer, UiButton, UiFormField, UiStatusBadge, EventChangeForm, EventRating],
  template: `
    <ui-page-header [title]="'development.events.title' | transloco" [subtitle]="'development.events.subtitle' | transloco">
      @if (canManage) { <button uiButton variant="primary" type="button" (click)="create()" data-test="ev-create">{{ 'development.events.create' | transloco }}</button> }
    </ui-page-header>
    <app-development-nav />
    @if (off()) {
      <ui-empty-state icon="graduation" [title]="'development.events.title' | transloco" [description]="'development.events.off' | transloco" data-test="ev-off" />
    } @else {
      <div class="bar">
        <button uiButton variant="ghost" size="sm" type="button" (click)="shift(-1)" data-test="ev-prev" [attr.aria-label]="(week() ? 'development.events.prevWeek' : 'development.events.prev') | transloco">‹</button>
        <strong data-test="ev-month" aria-live="polite">{{ periodTitle() }}</strong>
        <button uiButton variant="ghost" size="sm" type="button" (click)="shift(1)" data-test="ev-next" [attr.aria-label]="(week() ? 'development.events.nextWeek' : 'development.events.next') | transloco">›</button>
        <button uiButton size="sm" type="button" [disabled]="days().includes(today)" (click)="go(today)" data-test="ev-today">{{ 'development.events.today' | transloco }}</button>
        <span class="grow"></span>
        @for (x of filters(); track x.key) {
          <select [attr.aria-label]="x.label" (change)="pick(x.key, $any($event.target).value)" [attr.data-test]="'ev-filter-' + x.key">
            <option value="">{{ x.any }}</option>
            @for (o of x.options; track o.id) { <option [value]="o.id" [selected]="o.id === ls.v(x.key)">{{ o.name }}</option> }
          </select>
        }
        <div class="ui-seg" role="group" [attr.aria-label]="'development.events.view' | transloco">
          <button type="button" [attr.aria-pressed]="!week()" (click)="setWeek(false)" data-test="ev-view-month">{{ 'development.events.month' | transloco }}</button>
          <button type="button" [attr.aria-pressed]="week()" (click)="setWeek(true)" data-test="ev-view-week">{{ 'development.events.week' | transloco }}</button>
        </div>
      </div>
      @if (loaded() && filtered() && shown().length === 0) {
        <ui-empty-state icon="search" [title]="'app.nothingFound' | transloco" [description]="'app.nothingFoundText' | transloco" data-test="ev-none">
          <button uiButton type="button" (click)="resetFilters()" data-test="ev-reset">{{ 'app.resetFilters' | transloco }}</button>
        </ui-empty-state>
      } @else if (loaded() && events().length === 0) {
        <ui-empty-state icon="graduation" [title]="(week() ? 'development.events.empty.titleWeek' : 'development.events.empty.title') | transloco"
                        [description]="(canManage ? 'development.events.empty.textManage' : 'development.events.empty.textRead') | transloco" data-test="ev-empty" />
      }
      <table class="cal" [class.week]="week()" [attr.aria-label]="'development.events.calendar' | transloco" data-test="ev-calendar">
        <thead><tr>@for (d of weekdays; track d) { <th scope="col">{{ ('development.events.wd.' + d) | transloco }}</th> }</tr></thead>
        <tbody>
          @for (row of grid(); track $index) {
            <tr>
              @for (day of row; track $index) {
                <td [class.out]="!day" [class.today]="day === today">
                  @if (day) {
                    <div class="num">{{ +day.slice(8) }}</div>
                    @for (e of byDay().get(day) ?? []; track e.id) {
                      <button type="button" class="chip" [class.full]="e.freeSeats === 0" [class.cancelled]="e.status === 'cancelled'" (click)="open(e)" data-test="ev-chip">
                        @if (week()) {
                          <b>{{ time(e.startsAt) }}–{{ time(e.endsAt) }}</b>
                          <span>{{ e.title || e.courseTitle }}</span>
                          @if (e.location) { <span class="muted">{{ e.location }}</span> }
                          <span class="muted">{{ 'development.events.seats' | transloco: { taken: e.participantsCount, total: e.capacity } }}</span>
                        } @else { {{ time(e.startsAt) }} {{ e.title || e.courseTitle }} · {{ e.participantsCount }}/{{ e.capacity }} }
                      </button>
                    }
                  }
                </td>
              }
            </tr>
          }
        </tbody>
      </table>
    }

    @if (draft(); as d) {
      <ui-drawer [title]="(d.id ? 'development.events.edit' : 'development.events.create') | transloco" [width]="560" (closed)="draft.set(null)">
        <form class="form" (submit)="$event.preventDefault(); save()">
          <ui-form-field [label]="'development.events.f.course' | transloco" [required]="true" #fc>
            <select [id]="fc.controlId" [value]="d.courseId" (change)="patch({ courseId: $any($event.target).value })" data-test="ev-f-course">
              <option value="">—</option>
              @for (c of courses(); track c.courseId) { <option [value]="c.courseId" [selected]="c.courseId === d.courseId">{{ c.title }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field [label]="'development.events.f.title' | transloco" #ft>
            <input [id]="ft.controlId" maxlength="300" [value]="d.title" (input)="patch({ title: $any($event.target).value })" />
          </ui-form-field>
          @if (d.datesLocked) { <p class="muted" data-test="ev-dates-locked">{{ 'development.events.datesLocked' | transloco }}</p> }
          <div class="row">
            <ui-form-field [label]="'development.events.f.day' | transloco" [required]="true" #fd>
              <ui-date-input [inputId]="fd.controlId" [value]="d.day" [disabled]="d.datesLocked" (valueChange)="patch({ day: $event })" data-test="ev-f-day" />
            </ui-form-field>
            <ui-form-field [label]="'development.events.f.from' | transloco" #ff>
              <ui-time-input [inputId]="ff.controlId" [value]="d.from" [disabled]="d.datesLocked" (valueChange)="patch({ from: $event })" />
            </ui-form-field>
            <ui-form-field [label]="'development.events.f.to' | transloco" #fto>
              <ui-time-input [inputId]="fto.controlId" [value]="d.to" [disabled]="d.datesLocked" (valueChange)="patch({ to: $event })" />
            </ui-form-field>
          </div>
          <div class="row">
            <ui-form-field [label]="'development.events.f.capacity' | transloco" [required]="true" #fcap>
              <input [id]="fcap.controlId" type="number" min="1" [value]="d.capacity" (input)="patch({ capacity: +$any($event.target).value })" data-test="ev-f-capacity" />
            </ui-form-field>
            <ui-form-field [label]="'development.events.f.duration' | transloco" [hint]="'development.events.f.durationHint' | transloco" #fdu>
              <input [id]="fdu.controlId" type="number" min="0.5" step="0.5" [value]="d.duration" (input)="patch({ duration: $any($event.target).value })" />
            </ui-form-field>
          </div>
          <ui-form-field [label]="'development.events.f.location' | transloco" #fl>
            <input [id]="fl.controlId" maxlength="300" [value]="d.location" (input)="patch({ location: $any($event.target).value })" />
          </ui-form-field>
          <ui-form-field [label]="'development.events.f.link' | transloco" [hint]="'development.events.f.linkHint' | transloco" #fli>
            <input [id]="fli.controlId" maxlength="500" [value]="d.link" (input)="patch({ link: $any($event.target).value })" />
          </ui-form-field>
          <ui-form-field [label]="'development.events.f.responsible' | transloco" [required]="true" [hint]="d.responsibleName" #fr>
            <input [id]="fr.controlId" type="search" [placeholder]="'development.events.searchHint' | transloco" (input)="search($any($event.target).value, 'responsible')" data-test="ev-f-responsible" />
          </ui-form-field>
          @if (hitsFor() === 'responsible') {
            <ul class="hits">@for (h of hits(); track h.personId) { <li><button type="button" (click)="pickResponsible(h)" data-test="ev-hit">{{ h.fullName }} · {{ h.departmentName }}</button></li> }</ul>
          }
          <div class="actions">
            <button uiButton variant="primary" type="submit" [disabled]="saving() || !valid()" data-test="ev-save">{{ 'development.events.save' | transloco }}</button>
          </div>
        </form>
      </ui-drawer>
    }

    @if (over(); as body) {
      <ui-dialog [title]="'development.events.add.overTitle' | transloco" (closed)="over.set(null)">
        <p data-test="ev-over">{{ 'development.events.add.overText' | transloco: { cap: selected()?.capacity, taken: selected()?.participantsCount } }}</p>
        <div uiDialogActions class="row">
          <button uiButton variant="ghost" type="button" (click)="over.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="adding()" (click)="send(body, true)" data-test="ev-over-confirm">{{ 'development.events.add.overConfirm' | transloco }}</button>
        </div>
      </ui-dialog>
    }
    @if (selected(); as e) {
      <ui-drawer [title]="e.title || e.courseTitle" [subtitle]="day(e.startsAt) + ' ' + time(e.startsAt) + '–' + time(e.endsAt)" [width]="720" (closed)="close()">
        <dl class="facts">
          <dt>{{ 'development.events.f.course' | transloco }}</dt><dd>{{ e.courseTitle }}</dd>
          <dt>{{ 'development.events.f.responsible' | transloco }}</dt><dd>{{ e.responsibleName }}</dd>
          @if (e.location) { <dt>{{ 'development.events.f.location' | transloco }}</dt><dd>{{ e.location }}</dd> }
          @if (e.onlineLinkText) { <dt>{{ 'development.events.f.link' | transloco }}</dt><dd>{{ e.onlineLinkText }}</dd> }
          <dt>{{ 'development.events.status' | transloco }}</dt><dd><ui-status-badge>{{ ('development.events.st.' + e.status) | transloco }}</ui-status-badge>
            @if (+e.rescheduleCount > 0) { <span class="muted" data-test="ev-moved">{{ 'development.events.moved' | transloco: { n: e.rescheduleCount } }}</span> }</dd>
          @if (e.actualDate) { <dt>{{ 'development.fact.result' | transloco }}</dt><dd data-test="ev-result">{{ 'development.fact.resultText' | transloco: { date: iso(e.actualDate), hours: e.actualDurationHours, n: e.attendedCount, planned: e.participantsCount } }}</dd> }
          @if (e.cancelReason) { <dt>{{ 'development.events.change.reason' | transloco }}</dt><dd data-test="ev-cancel-reason">{{ e.cancelReason }}</dd> }
        </dl>
        @if (e.manageable && !change()) {
          <div class="actions">
            @if (e.status === 'planned') {
              <button uiButton variant="ghost" size="sm" type="button" (click)="edit(e)" data-test="ev-edit">{{ 'development.events.edit' | transloco }}</button>
              <button uiButton variant="ghost" size="sm" type="button" (click)="change.set('reschedule')" data-test="ev-reschedule">{{ 'development.events.change.reschedule' | transloco }}</button>
            }
            @if (e.status === 'planned' || e.status === 'in_progress') {
              <button uiButton variant="ghost" size="sm" type="button" (click)="change.set('cancel')" data-test="ev-cancel">{{ 'development.events.change.cancel' | transloco }}</button>
            }
          </div>
        }
        @if (factOpen()) { <p><a uiButton [variant]="e.status === 'done' ? 'secondary' : 'primary'" [routerLink]="['/development/events', e.id, 'fact']" data-test="ev-fact">{{ ('development.fact.' + (e.status === 'done' ? 'view' : 'title')) | transloco }}</a></p> }
        @if (change(); as mode) { <app-event-change [event]="e" [mode]="mode" (closed)="change.set(null)" (done)="changed($event)" (stale)="refreshCard(e.id)" /> }
        @if (canManage && e.status === 'done') { <app-event-rating [eventId]="e.id" /> }
        @if (history().length) {
          <h3>{{ 'development.events.history' | transloco }}</h3>
          <ul class="history" data-test="ev-history">
            @for (h of history(); track h.at) {
              <li>{{ day(h.oldStartsAt) }} {{ time(h.oldStartsAt) }} → {{ day(h.newStartsAt) }} {{ time(h.newStartsAt) }}@if (h.reason) { · {{ h.reason }} }</li>
            }
          </ul>
        }

        @if (fill(); as f) {
          <h3>{{ 'development.events.fill.title' | transloco }}</h3>
          <p data-test="ev-fill-total">{{ 'development.events.fill.total' | transloco: { n: f.participantsCount, cap: f.capacity, free: f.freeSeats } }}</p>
          <table class="grid" data-test="ev-fill">
            <thead><tr><th scope="col">{{ 'development.events.fill.department' | transloco }}</th><th scope="col">{{ 'development.events.fill.enterprise' | transloco }}</th><th scope="col">{{ 'development.events.fill.count' | transloco }}</th></tr></thead>
            <tbody>
              @for (r of f.rows; track r.departmentId) { <tr><td>{{ r.departmentName }}</td><td>{{ r.enterpriseName ?? '—' }}</td><td>{{ r.count }}</td></tr> }
              @if (+f.otherCount > 0) { <tr data-test="ev-fill-other"><td colspan="2">{{ 'development.events.fill.other' | transloco }}</td><td>{{ f.otherCount }}</td></tr> }
            </tbody>
          </table>
        }

        @if (canEnroll && e.status === 'planned') {
          <h3>{{ 'development.events.add.title' | transloco }}</h3>
          @if (e.freeSeats === 0 && !canManage) { <p class="muted" data-test="ev-no-seats">{{ 'development.events.add.noSeats' | transloco }}</p> }
          @else {
            <p class="muted">{{ (canManage ? 'development.events.add.hintManage' : 'development.events.add.hintManager') | transloco: { free: e.freeSeats } }}</p>
            <fieldset class="tree" data-test="ev-tree">
              <legend>{{ 'development.events.add.departments' | transloco }}</legend>
              @for (dep of departments(); track dep.id) {
                <label [style.padding-left.px]="16 * +dep.depth"><input type="checkbox" [checked]="picked().has(dep.id)" (change)="toggle(dep.id)" data-test="ev-dep" /> {{ dep.name }}</label>
              }
            </fieldset>
            <input type="search" [placeholder]="'development.events.add.person' | transloco" [attr.aria-label]="'development.events.add.person' | transloco"
                   (input)="search($any($event.target).value, 'participant')" data-test="ev-person" />
            @if (hitsFor() === 'participant') {
              <ul class="hits">@for (h of hits(); track h.personId) { <li><button type="button" (click)="pickPerson(h)">{{ h.fullName }} · {{ h.departmentName }}</button></li> }</ul>
            }
            @if (persons().length) { <p data-test="ev-persons">{{ personsLabel() }}</p> }
            <div class="actions">
              <button uiButton variant="primary" type="button" [disabled]="adding() || (picked().size === 0 && persons().length === 0)" (click)="add()" data-test="ev-add">{{ 'development.events.add.submit' | transloco }}</button>
              @if (canManage && needCalc()) {
                <button uiButton variant="ghost" type="button" [disabled]="adding()" (click)="addFromNeed()" data-test="ev-add-need">{{ 'development.events.add.fromNeed' | transloco: { year: needCalc()!.year } }}</button>
              }
            </div>
          }
        }

        <h3>{{ 'development.events.people.title' | transloco }}</h3>
        @if (participants().length === 0) { <p class="muted" data-test="ev-people-empty">{{ 'development.events.people.empty' | transloco }}</p> }
        @else {
          <table class="grid" data-test="ev-people">
            <tbody>
              @for (p of participants(); track p.personId) {
                <tr>
                  <td>{{ p.fullName }}@if (p.attended !== null) { <span class="muted"> · {{ ('development.fact.' + (p.attended ? (p.planned ? 'present' : 'unplanned') : 'absent')) | transloco }}</span> }</td><td>{{ p.departmentName ?? '—' }}</td><td>{{ p.positionName ?? '—' }}</td>
                  <td>@if (p.removable) { <button uiButton variant="ghost" size="sm" type="button" (click)="remove(p)" data-test="ev-remove">{{ 'development.events.people.remove' | transloco }}</button> }</td>
                </tr>
              }
            </tbody>
          </table>
        }
      </ui-drawer>
    }
  `,
  styles: `
    .bar { display: flex; gap: var(--space-2, 8px); align-items: center; margin-bottom: var(--space-3, 12px); }
    .cal { width: 100%; border-collapse: collapse; table-layout: fixed; }
    .cal th { text-align: left; font-weight: 600; padding: 4px 6px; color: var(--ui-mute); }
    .cal td { vertical-align: top; height: 96px; border: 1px solid var(--ui-line); padding: 4px; }
    .cal td.today { background: var(--ui-acc-2); }
    .cal td.today .num { color: var(--ui-acc); font-weight: 700; }
    .cal.week td { height: 320px; }
    .cal.week .chip { white-space: normal; padding: 6px 8px; margin-top: 6px; background: var(--ui-bg); border: 1px solid var(--ui-line-2); }
    .cal.week .chip > * { display: block; }
    .cal.week .chip:hover { border-color: var(--ui-acc); }
    .grow { flex: 1; }
    .cal td.out { background: var(--ui-bg-2); }
    .num { font-size: 12px; color: var(--ui-mute); }
    .chip { display: block; width: 100%; text-align: left; margin-top: 2px; padding: 2px 4px; border: 0; border-radius: 4px; background: var(--ui-acc-2); color: var(--ui-ink);
      font: inherit; font-size: 12px; cursor: pointer; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .chip.cancelled { text-decoration: line-through; color: var(--ui-mute); }
    .history { margin: 0; padding-left: 18px; }
    .chip.full { background: var(--ui-bg-2); }
    .form { display: flex; flex-direction: column; gap: var(--space-3, 12px); }
    .row { display: flex; gap: var(--space-3, 12px); }
    .actions { display: flex; gap: var(--space-2, 8px); margin-top: var(--space-2, 8px); }
    .hits { list-style: none; margin: 0; padding: 0; }
    .hits button { border: 0; background: none; padding: 4px 0; cursor: pointer; font: inherit; text-align: left; }
    .tree { flex: none; display: flex; flex-direction: column; max-height: 220px; overflow: auto; border: 1px solid var(--ui-line); padding: 8px; margin: 0 0 8px; }
    .facts { display: grid; grid-template-columns: 180px 1fr; gap: 4px 12px; }
    .grid { width: 100%; border-collapse: collapse; }
    .grid td, .grid th { text-align: left; padding: 4px 6px; border-bottom: 1px solid var(--ui-line); }
    .muted { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TrainingEvents {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);

  protected readonly canManage = this.auth.hasPermission(PERMISSIONS.learningEventsManage);
  protected readonly canEnroll = this.canManage || this.auth.hasPermission(PERMISSIONS.learningEventsFact);
  protected readonly weekdays = ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun'];
  protected readonly today = kyivDay(new Date().toISOString());
  /** Вигляд і день — в адресі: «Назад» і посилання відкривають той самий тиждень. */
  protected readonly ls = listState('training-events');
  protected readonly week = computed(() => this.ls.v('view') === 'week');
  /** День, навколо якого показано місяць або тиждень. */
  protected readonly anchor = computed(() => (/^\d{4}-(0[1-9]|1[0-2])-([0-2]\d|3[01])$/.test(this.ls.v('day')) ? this.ls.v('day') : this.today));
  protected readonly month = computed(() => ({ y: Number(this.anchor().slice(0, 4)), m: Number(this.anchor().slice(5, 7)) }));
  protected readonly events = signal<LearningEventDto[]>([]);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly filtered = computed(() => !!(this.ls.v('course') || this.ls.v('enterprise')));
  protected readonly shown = computed(() => {
    const course = this.ls.v('course');
    const enterprise = this.ls.v('enterprise');
    return this.events().filter((e) => (!course || e.courseId === course) && (!enterprise || e.enterpriseId === enterprise));
  });
  /** Фільтри виду й підприємства — із заходів показаного періоду; обране лишається в переліку, навіть коли в періоді його немає. */
  protected readonly filters = computed(() => ([['course', (e: LearningEventDto) => [e.courseId, e.courseTitle]], ['enterprise', (e: LearningEventDto) => [e.enterpriseId, e.enterpriseName]]] as const)
    .map(([key, of]) => {
      const map = new Map<string, string>();
      for (const e of this.events()) { const [id, name] = of(e); if (id) map.set(id, name ?? '—'); }
      const chosen = this.ls.v(key);
      if (chosen && !map.has(chosen)) map.set(chosen, this.t.translate('development.events.filter.chosen'));
      return { key, label: this.t.translate(`development.events.filter.${key}`), any: this.t.translate(`development.events.filter.${key}Any`),
        options: [...map].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name, 'uk')) };
    }));
  protected readonly grid = computed(() => (this.week() ? [weekOf(this.anchor())] : monthGrid(this.month().y, this.month().m)));
  /** Показані дні за порядком. */
  protected readonly days = computed(() => this.grid().flat().filter((d): d is string => !!d));
  protected readonly byDay = computed(() => {
    const map = new Map<string, LearningEventDto[]>();
    for (const e of this.shown()) {
      const d = kyivDay(e.startsAt);
      map.set(d, [...(map.get(d) ?? []), e]);
    }
    return map;
  });
  protected readonly periodTitle = computed(() => (this.week() ? `${this.iso(this.days()[0])} – ${this.iso(this.days()[6])}` : this.monthTitle()));
  private readonly monthTitle = computed(() =>
    new Intl.DateTimeFormat('uk-UA', { month: 'long', year: 'numeric', timeZone: 'UTC' }).format(new Date(Date.UTC(this.month().y, this.month().m - 1, 15))));

  protected readonly courses = signal<LearningTrainingTypeDto[]>([]);
  protected readonly draft = signal<Draft | null>(null);
  protected readonly saving = signal(false);
  protected readonly valid = computed(() => {
    const d = this.draft();
    return !!d && !!d.courseId && !!d.day && !!d.from && !!d.to && d.to > d.from && d.capacity >= 1 && !!d.responsibleId;
  });

  protected readonly selected = signal<LearningEventDto | null>(null);
  protected readonly fill = signal<LearningEventFillDto | null>(null);
  protected readonly participants = signal<LearningEventParticipantDto[]>([]);
  protected readonly departments = signal<LearningEventDepartmentDto[]>([]);
  protected readonly picked = signal<Set<string>>(new Set());
  protected readonly persons = signal<LearningEventPersonHitDto[]>([]);
  protected readonly personsLabel = computed(() => this.persons().map((p) => p.fullName).join(', '));
  protected readonly hits = signal<LearningEventPersonHitDto[]>([]);
  protected readonly hitsFor = signal<'responsible' | 'participant' | null>(null);
  protected readonly adding = signal(false);
  /** Запис, який не вмістився у вільні місця й чекає підтвердження. */
  protected readonly over = signal<LearningEventParticipantsBody | null>(null);
  private readonly errors = inject(DevErrors);
  protected readonly needCalc = signal<LearningNeedCalcDto | null>(null);
  protected readonly change = signal<EventChange | null>(null);
  protected readonly history = signal<LearningEventRescheduleDto[]>([]);
  /** «Внести факт» — тому, кому дозволить сервер, з дня заходу. */
  protected readonly factOpen = computed(() => { const e = this.selected(); return !!e?.canRecordFact && kyivDay(e.startsAt) <= kyivDay(new Date().toISOString()); });
  private searchId = 0;
  private loadId = 0;

  constructor() {
    this.load();
  }

  protected iso(day: string): string { return `${day.slice(8)}.${day.slice(5, 7)}.${day.slice(0, 4)}`; }
  protected day(iso: string): string { return kyivDate(iso); }
  protected time(iso: string): string { return kyivTime(iso); }

  protected shift(delta: number): void {
    const { y, m } = this.month();
    this.go((this.week() ? new Date(Date.parse(`${this.anchor()}T00:00:00Z`) + delta * 7 * 86_400_000) : new Date(Date.UTC(y, m - 1 + delta, 1))).toISOString().slice(0, 10));
  }

  protected go(day: string): void {
    void this.ls.set({ day: day === this.today ? '' : day });
    this.load();
  }

  protected pick(key: string, value: string): void { void this.ls.set({ [key]: value }); }
  protected resetFilters(): void { void this.ls.set({ course: '', enterprise: '' }); }

  protected setWeek(on: boolean): void {
    if (on === this.week()) return;
    void this.ls.set({ view: on ? 'week' : '' });
    this.load();
  }

  private load(): void {
    const days = this.days();
    const id = ++this.loadId;
    this.api.listTrainingEvents({ from: days[0], to: days[days.length - 1] }).subscribe({
      next: (list) => { if (id !== this.loadId) return; this.events.set(list.items); this.loaded.set(true); },
      error: (e: unknown) => { this.loaded.set(true); if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); },
    });
  }

  // ---- Створення й зміна ----

  private loadCourses(): void {
    if (this.courses().length) return;
    this.api.listTrainingTypes({ mandatory: 'mandatory', limit: 200 }).subscribe({ next: (p) => this.courses.set(p.items) });
  }

  protected create(): void {
    this.loadCourses();
    const days = this.days();
    this.draft.set({ id: null, version: null, courseId: '', title: '', day: days.includes(this.today) ? this.today : days[0], from: '09:00', to: '13:00', duration: '', location: '', link: '',
      responsibleId: '', responsibleName: '', capacity: 20, enterpriseId: '', datesLocked: false });
  }

  protected edit(e: LearningEventDto): void {
    this.loadCourses();
    this.draft.set({ id: e.id, version: e.version, courseId: e.courseId, title: e.title ?? '', day: kyivDay(e.startsAt), from: kyivTime(e.startsAt), to: kyivTime(e.endsAt),
      duration: String(e.durationHours), location: e.location ?? '', link: e.onlineLinkText ?? '', responsibleId: e.responsiblePersonId, responsibleName: e.responsibleName,
      capacity: Number(e.capacity), enterpriseId: e.enterpriseId ?? '', datesLocked: e.datesLocked });
  }

  protected patch(p: Partial<Draft>): void { const d = this.draft(); if (d) this.draft.set({ ...d, ...p }); }

  protected save(): void {
    const d = this.draft();
    if (!d || !this.valid()) return;
    const body = {
      courseId: d.courseId, title: d.title || null, startsAt: kyivIso(d.day, d.from), endsAt: kyivIso(d.day, d.to), durationHours: d.duration ? Number(d.duration) : null,
      location: d.location || null, onlineLinkText: d.link || null, responsiblePersonId: d.responsibleId, capacity: d.capacity, enterpriseId: d.enterpriseId || null,
      version: d.version,
    };
    this.saving.set(true);
    const call = d.id ? this.api.updateTrainingEvent({ id: d.id, body }) : this.api.createTrainingEvent({ body });
    call.subscribe({
      next: (e) => {
        this.saving.set(false);
        this.draft.set(null);
        this.toast.success(this.t.translate('development.events.saved'));
        this.load();
        if (this.selected()?.id === e.id) this.selected.set(e);
      },
      error: () => this.saving.set(false),
    });
  }

  protected search(q: string, target: 'responsible' | 'participant'): void {
    const id = ++this.searchId;
    if (q.trim().length < 3) { this.hits.set([]); this.hitsFor.set(null); return; }
    this.api.searchTrainingEventPeople({ q }).subscribe({ next: (h) => { if (id === this.searchId) { this.hits.set(h); this.hitsFor.set(target); } } });
  }

  protected pickResponsible(h: LearningEventPersonHitDto): void {
    this.patch({ responsibleId: h.personId, responsibleName: h.fullName });
    this.hitsFor.set(null);
  }

  // ---- Картка заходу ----

  protected open(e: LearningEventDto): void {
    this.selected.set(e);
    this.change.set(null);
    this.history.set([]);
    this.picked.set(new Set());
    this.persons.set([]);
    this.refreshCard(e.id);
    if (this.canEnroll && !this.departments().length) this.api.listTrainingEventDepartments().subscribe({ next: (d) => this.departments.set(d) });
    if (this.canManage) {
      this.needCalc.set(null);
      this.api.listNeedCalcs({ year: Number(kyivDay(e.startsAt).slice(0, 4)) }).subscribe({
        next: (l) => this.needCalc.set(l.items.find((c) => c.status === 'done' && (c.courseId === null || c.courseId === e.courseId)) ?? null),
      });
    }
  }

  protected close(): void { this.selected.set(null); this.fill.set(null); this.participants.set([]); }

  /** Перенесено або скасовано: картка й календар — з сервера. */
  protected changed(e: LearningEventDto): void {
    this.change.set(null);
    this.selected.set(e);
    this.refreshCard(e.id);
    this.load();
  }

  protected refreshCard(id: string): void {
    if (Number(this.selected()?.rescheduleCount ?? 0) > 0) this.api.listTrainingEventReschedules({ id }).subscribe({ next: (h) => { if (this.selected()?.id === id) this.history.set(h); } });
    this.api.getTrainingEventFill({ id }).subscribe({ next: (f) => this.fill.set(f) });
    this.api.listTrainingEventParticipants({ id, limit: 200 }).subscribe({ next: (p) => this.participants.set(p.items) });
    this.api.getTrainingEvent({ id }).subscribe({ next: (e) => { if (this.selected()?.id === id) this.selected.set(e); } });
  }

  protected toggle(id: string): void {
    const next = new Set(this.picked());
    if (next.has(id)) next.delete(id); else next.add(id);
    this.picked.set(next);
  }

  protected pickPerson(h: LearningEventPersonHitDto): void {
    if (!this.persons().some((p) => p.personId === h.personId)) this.persons.set([...this.persons(), h]);
    this.hitsFor.set(null);
  }

  protected add(): void {
    this.send({ departmentIds: [...this.picked()], positionIds: null, personIds: this.persons().map((p) => p.personId), fromNeed: null });
  }

  protected addFromNeed(): void {
    const calc = this.needCalc();
    if (calc) this.send({ departmentIds: null, positionIds: null, personIds: null, fromNeed: { calcId: calc.id, enterpriseId: this.selected()?.enterpriseId ?? null } });
  }

  protected send(body: LearningEventParticipantsBody, allowOver = false): void {
    const e = this.selected();
    if (!e) return;
    this.adding.set(true);
    this.api.addTrainingEventParticipants({ id: e.id, body: { ...body, allowOver } }, quiet()).subscribe({
      next: (r) => {
        this.adding.set(false);
        this.over.set(null);
        this.picked.set(new Set());
        this.persons.set([]);
        this.toast.success(this.t.translate('development.events.add.done', { added: r.added, existing: r.skippedExisting, inactive: r.skippedInactive }));
        this.refreshCard(e.id);
        this.load();
      },
      error: (err: unknown) => {
        this.adding.set(false);
        // Місць не вистачає: адміністратор навчання може записати понад місткість, але свідомо; керівникові сервер відмовляє.
        if (this.canManage && !allowOver && problemOf(err).code === 'capacity_exceeded') { this.over.set(body); return; }
        this.over.set(null);
        this.errors.show(err);
      },
    });
  }

  protected remove(p: LearningEventParticipantDto): void {
    const e = this.selected();
    if (!e) return;
    this.api.removeTrainingEventParticipant({ id: e.id, personId: p.personId }).subscribe({ next: () => { this.refreshCard(e.id); this.load(); } });
  }
}
