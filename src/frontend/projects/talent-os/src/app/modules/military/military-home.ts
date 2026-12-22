import { MILITARY_DUE_DAYS } from '../home/home-sources';
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MilitaryRecordItemDto, MilitaryService, MilitarySummaryDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiIcon, UiPageHeader } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { SearchField } from '../../core/search-field';
import { PERMISSIONS } from '../../core/permissions';
import { CONTROL_STYLES, daysTone, num, quiet, stepState, thresholdsOf } from '../hr-control/control-common';
import { ControlTaskList } from '../hr-control/task-list';
import { ChangesList } from './changes-list';
import { REGISTRATION_STATUSES, RESERVATION_THRESHOLDS, SERVICE_STATUSES, stepAudience } from './military-common';

type Tab = 'records' | 'changes' | 'tasks';
const PAGE_SIZE = 25;

/**
 * «Військовий облік» (`/military`): позначка доступу, плитки, реєстр «Працівник / Підрозділ / Бронь до / Залишилось / Ланцюжок / Стан»,
 * зміни за тиждень й задачі. Кнопки «Звіт для ТЦК» немає. Кожен запит пишеться на сервері в журнал доступу.
 */
@Component({
  selector: 'app-military-home',
  imports: [
    UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiEmptyState, UiIcon, RouterLink, TranslocoPipe, KyivDatePipe, HasPermissionDirective, SearchField,
    ControlTaskList, ChangesList,
  ],
  template: `
    <ui-page-header [title]="'military.title' | transloco" [subtitle]="'military.subtitle' | transloco">
      <span class="chip access" data-test="military-access"><ui-icon name="shield" [size]="12" /> {{ 'military.access' | transloco }}</span>
      @if (lastCheckAt(); as at) {
        <span class="mute small" data-test="military-last-check">{{ 'military.lastCheck' | transloco: { at: (at | kyivDate: true) } }}</span>
      }
      <a *hasPermission="perms.militaryImport" uiButton variant="primary" routerLink="/military/import" data-test="military-import-link">{{ 'military.import.title' | transloco }}</a>
    </ui-page-header>

    @if (off()) {
      <ui-empty-state icon="info" [title]="'military.off.title' | transloco" [description]="'military.off.text' | transloco" data-test="military-off" />
    } @else {
      @if (summary(); as s) {
        <div class="tiles" data-test="military-tiles">
          <div class="tile" data-test="tile-liable"><span class="l">{{ 'military.tiles.liable' | transloco }}</span><span class="n">{{ num(s.liable) }}</span></div>
          <div class="tile" data-test="tile-reserved"><span class="l">{{ 'military.tiles.reserved' | transloco }}</span><span class="n">{{ num(s.reserved) }}</span>
            <span class="s">{{ 'military.tiles.reservedPercent' | transloco: { n: num(s.reservedPercent) } }}</span></div>
          <div class="tile" data-test="tile-deferred"><span class="l">{{ 'military.tiles.deferred' | transloco }}</span><span class="n">{{ num(s.deferred) }}</span></div>
          <button type="button" class="tile act" [class.on]="dueWithin() === dueDays" [attr.aria-pressed]="dueWithin() === dueDays" (click)="setDue(dueDays)" data-test="tile-due">
            <span class="l">{{ 'military.tiles.dueSoon' | transloco }}</span><span class="n">{{ num(s.reservationDueSoon) }}</span></button>
          <button type="button" class="tile act" [class.on]="dueWithin() === undefined" [attr.aria-pressed]="dueWithin() === undefined" (click)="setDue(undefined)" data-test="tile-all">
            <span class="l">{{ 'military.tiles.allRecords' | transloco }}</span><span class="n">{{ num(s.total) }}</span></button>
          <div class="tile" data-test="tile-mobilized"><span class="l">{{ 'military.tiles.mobilized' | transloco }}</span><span class="n">{{ num(s.mobilized) }}</span></div>
          <div class="tile" data-test="tile-demobilized"><span class="l">{{ 'military.tiles.demobilized' | transloco }}</span><span class="n">{{ num(s.demobilized) }}</span></div>
          <div class="tile" data-test="tile-details"><span class="l">{{ 'military.tiles.detailsChanged' | transloco }}</span><span class="n">{{ num(s.detailsChanged) }}</span></div>
        </div>
      }

      <div class="tabs" role="tablist" [attr.aria-label]="'military.tabs.label' | transloco">
        @for (t of tabs; track t) {
          <button type="button" class="tab" role="tab" [attr.aria-selected]="tab() === t" (click)="setTab(t)" [attr.data-test]="'tab-' + t">{{ 'military.tabs.' + t | transloco }}</button>
        }
      </div>

      @switch (tab()) {
        @case ('records') {
          <div class="filters">
            <app-search-field [label]="'military.records.search' | transloco" [value]="query()" (searched)="applyQuery($event)" />
            <ui-form-field #st [label]="'military.records.status' | transloco">
              <select [id]="st.controlId" (change)="setFilter('status', $any($event.target).value)" data-test="filter-registration">
                <option value="">{{ 'military.records.any' | transloco }}</option>
                @for (s of registrations; track s) { <option [value]="s" [selected]="ls.v('status') === s">{{ 'military.registration.' + s | transloco }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #sv [label]="'military.records.service' | transloco">
              <select [id]="sv.controlId" (change)="setFilter('service', $any($event.target).value)" data-test="filter-service">
                <option value="">{{ 'military.records.any' | transloco }}</option>
                @for (s of services; track s) { <option [value]="s" [selected]="ls.v('service') === s">{{ 'military.service.' + s | transloco }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #rs [label]="'military.records.reserved' | transloco">
              <select [id]="rs.controlId" (change)="setFilter('reserved', $any($event.target).value)" data-test="filter-reserved">
                <option value="">{{ 'military.records.any' | transloco }}</option>
                <option value="true" [selected]="ls.v('reserved') === 'true'">{{ 'military.records.reservedYes' | transloco }}</option>
                <option value="false" [selected]="ls.v('reserved') === 'false'">{{ 'military.records.reservedNo' | transloco }}</option>
              </select>
            </ui-form-field>
            <ui-form-field #df [label]="'military.records.deferred' | transloco">
              <select [id]="df.controlId" (change)="setFilter('deferred', $any($event.target).value)" data-test="filter-deferred">
                <option value="">{{ 'military.records.any' | transloco }}</option>
                <option value="true" [selected]="ls.v('deferred') === 'true'">{{ 'military.records.deferredYes' | transloco }}</option>
                <option value="false" [selected]="ls.v('deferred') === 'false'">{{ 'military.records.deferredNo' | transloco }}</option>
              </select>
            </ui-form-field>
            <ui-form-field #dw [label]="'military.records.dueWithin' | transloco">
              <select [id]="dw.controlId" (change)="setFilter('dueWithin', $any($event.target).value)" data-test="filter-due">
                <option value="">{{ 'military.records.any' | transloco }}</option>
                <option value="30" [selected]="dueWithin() === 30">{{ 'military.records.due30' | transloco }}</option>
                <option value="60" [selected]="dueWithin() === 60">{{ 'military.records.due60' | transloco }}</option>
                <option value="90" [selected]="dueWithin() === 90">{{ 'military.records.due90' | transloco }}</option>
              </select>
            </ui-form-field>
          </div>
          <ui-data-table
            [caption]="'military.tabs.records' | transloco" [columns]="columns" [rows]="rows()" [hasMore]="nextCursor() !== null"
            [loading]="loading()" [clickable]="true" rowKey="id" [emptyTitle]="'military.records.empty' | transloco" [emptyDescription]="'military.records.emptyText' | transloco"
            [loadMoreLabel]="'military.records.more' | transloco" [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)" (rowActivate)="open($any($event))">
            <ng-template uiCell="personName" let-row>
              @if ($any(row).personName) { <strong data-test="record-person">{{ $any(row).personName }}</strong><div class="mute small">{{ $any(row).positionName }}</div> } @else { <span class="mute">—</span> }
            </ng-template>
            <ng-template uiCell="departmentName" let-row>{{ $any(row).departmentName ?? '—' }}</ng-template>
            <ng-template uiCell="reservedUntil" let-row>
              @if ($any(row).reservedUntil) { <span class="ui-mono">{{ $any(row).reservedUntil | kyivDate }}</span> } @else { <span class="mute">—</span> }
            </ng-template>
            <ng-template uiCell="daysLeft" let-row>
              @if ($any(row).daysLeft !== null) { <span class="chip" [class.bad]="tone(row) === 'bad'" [class.warn]="tone(row) === 'warn'" data-test="record-left">{{ left(row) }}</span> } @else { <span class="mute">—</span> }
            </ng-template>
            <ng-template uiCell="steps" let-row>
              <span class="chips" data-test="record-steps">
                @for (th of thresholds(row); track th) {
                  <span class="chip" [class.ok]="state(row, th) === 'sent'" [class.pending]="state(row, th) === 'pending'" [attr.data-state]="state(row, th)"
                        [attr.title]="hint(row, th)">{{ th }}</span>
                }
              </span>
            </ng-template>
            <ng-template uiCell="state" let-row>
              <div class="chips">
                <span class="chip">{{ 'military.registration.' + $any(row).registrationStatus | transloco }}</span>
                @if ($any(row).serviceStatus !== 'none') { <span class="chip warn">{{ 'military.service.' + $any(row).serviceStatus | transloco }}</span> }
                @if ($any(row).deferred) {
                  <span class="chip" data-test="record-deferred">{{ $any(row).deferredUntil ? ('military.records.deferredUntil' | transloco: { date: ($any(row).deferredUntil | kyivDate) }) : ('military.deferredLabel.yes' | transloco) }}</span>
                }
                @if ($any(row).removed) { <span class="chip">{{ 'military.records.removedFromSource' | transloco }}</span> }
                @if ($any(row).taskStage) { <span class="chip ok" data-test="record-stage">{{ 'hrControl.stages.' + $any(row).taskStage | transloco }}</span> }
              </div>
            </ng-template>
          </ui-data-table>
        }
        @case ('changes') { <app-military-changes [summary]="summary()" (unavailable)="off.set(true)" /> }
        @case ('tasks') { <app-control-task-list [military]="true" (unavailable)="off.set(true)" /> }
      }
    }
  `,
  styles: `${CONTROL_STYLES} .tile.act { text-align: left; cursor: pointer; font: inherit; color: inherit; } .tile.act.on { border-color: var(--ui-acc); box-shadow: 0 0 0 1px var(--ui-acc); } .access { display: inline-flex; gap: 4px; align-items: center; background: var(--ui-warn-2); color: var(--ui-warn); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MilitaryHome implements OnInit {
  private readonly api = inject(MilitaryService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly num = num;
  protected readonly tabs: Tab[] = ['records', 'changes', 'tasks'];
  protected readonly registrations = REGISTRATION_STATUSES;
  protected readonly services = SERVICE_STATUSES;
  /** Вкладка, пошук, фільтри й довжина списку — в адресі (`?tab=…&q=…&due=60&pg=2`): повернення з картки запису їх відновлює. */
  protected readonly ls = listState('military');
  protected readonly tab = signal<Tab>((this.tabs as string[]).includes(this.ls.v('tab')) ? (this.ls.v('tab') as Tab) : 'records');
  protected readonly summary = signal<MilitarySummaryDto | null>(null);
  protected readonly off = signal(false);
  /** Остання перевірка строків бронювання (власний запуск military-deadlines; на екрані HR військових запусків немає). */
  protected readonly lastCheckAt = computed(() => {
    const r = this.summary()?.lastDeadlines;
    return r?.finishedAt ?? r?.startedAt ?? null;
  });
  protected readonly rows = signal<MilitaryRecordItemDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  /** Пошук за ПІБ — лише в пам'яті вкладки, не в адресі. */
  protected readonly query = signal(this.ls.text('q'));
  private filters: { q?: string; status?: string; service?: string; reserved?: boolean; deferred?: boolean; dueWithin?: number } = {
    q: this.ls.text('q').trim() || undefined, status: this.ls.v('status') || undefined, service: this.ls.v('service') || undefined,
    reserved: this.ls.v('reserved') ? this.ls.v('reserved') === 'true' : undefined,
    deferred: this.ls.v('deferred') ? this.ls.v('deferred') === 'true' : undefined, dueWithin: Number(this.ls.v('due')) || undefined,
  };
  private seq = 0;

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`military.records.columns.${k}`);
    return [
      { key: 'personName', header: t('person') }, { key: 'departmentName', header: t('department') }, { key: 'reservedUntil', header: t('until'), mono: true },
      { key: 'daysLeft', header: t('left') }, { key: 'steps', header: t('steps') }, { key: 'state', header: t('state') },
    ];
  })();

  protected router = inject(Router);

  ngOnInit(): void {
    this.api.getMilitarySummary({}, quiet()).subscribe({
      next: (s) => this.summary.set(s),
      error: (e) => { if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); },
    });
    this.load(true);
  }

  protected applyQuery(q: string): void {
    this.query.set(q);
    this.filters = { ...this.filters, q: q || undefined };
    this.ls.setText('q', q);
    void this.ls.set({});
    this.load(true);
  }

  protected setFilter(key: 'status' | 'service' | 'reserved' | 'deferred' | 'dueWithin', value: string): void {
    const v = value === '' ? undefined : key === 'reserved' || key === 'deferred' ? value === 'true' : key === 'dueWithin' ? Number(value) : value;
    this.filters = { ...this.filters, [key]: v };
    if (key === 'dueWithin') this.dueWithin.set(v as number | undefined);
    this.ls.set({ [key === 'dueWithin' ? 'due' : key]: v === undefined ? '' : String(v) });
    this.load(true);
  }

  /** Плитка «Бронювання закінчується» (F-107): той самий список з `dueWithin` (вікно лічильника — 60 днів); «Усі записи» скидає лише його. */
  protected readonly dueDays = MILITARY_DUE_DAYS;
  protected readonly dueWithin = signal<number | undefined>(this.filters.dueWithin);
  protected setDue(days: number | undefined): void {
    this.dueWithin.set(days);
    this.filters = { ...this.filters, dueWithin: days };
    this.ls.set({ due: days === undefined ? '' : String(days) });
    this.load(true);
  }

  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    const seq = ++this.seq;
    this.loading.set(true);
    this.api.listMilitaryRecords({ ...this.filters, cursor: reset ? undefined : (this.nextCursor() ?? undefined), limit: PAGE_SIZE }, quiet()).subscribe({
      next: (page) => {
        if (seq !== this.seq) return;
        this.rows.update((r) => (reset ? page.items : [...r, ...page.items]));
        this.nextCursor.set(page.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(reset, !!page.nextCursor)) this.load(false);
      },
      error: (e) => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true);
      },
    });
  }

  /** Вкладка перемикається після завершення навігації: вкладний список читає стан із уже оновленої адреси. */
  protected setTab(t: Tab): void { void this.ls.set({ tab: t === 'records' ? '' : t, t_status: '', t_area: '', t_mine: '', t_pg: '' }).then(() => this.tab.set(t)); }

  protected open(row: MilitaryRecordItemDto): void { this.ls.opened(row.id); void this.router.navigate(['/military/records', row.id]); }

  protected tone = (r: MilitaryRecordItemDto) => (r.daysLeft == null ? 'neutral' : daysTone(num(r.daysLeft)));
  protected left(r: MilitaryRecordItemDto): string {
    const n = num(r.daysLeft);
    return n < 0 ? this.i18n.translate('hrControl.daysOverdue', { n: -n }) : this.i18n.translate('hrControl.days', { n });
  }
  protected thresholds = (r: MilitaryRecordItemDto) => thresholdsOf(r.steps, RESERVATION_THRESHOLDS);
  protected state = (r: MilitaryRecordItemDto, th: number) => stepState(r.steps, th);
  protected hint(r: MilitaryRecordItemDto, th: number): string {
    const step = r.steps.find((s) => num(s.threshold) === th);
    const state = this.i18n.translate(`military.chain.${stepState(r.steps, th)}`);
    return step ? `${th}: ${this.i18n.translate(`military.chain.${stepAudience(step)}`)} · ${state}` : `${th}: ${state}`;
  }
}
