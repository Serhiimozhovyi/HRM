import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrControlDeadlineDto, HrControlKindCountDto, HrControlService, HrControlSummaryDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { RealtimeService } from '../../core/realtime/realtime.service';
import {
  CONTROL_STYLES, DEADLINE_KINDS, daysTone, num, quiet, stepState, thresholdsOf,
} from './control-common';
import { ControlFeatures } from './control-features';
import { ControlTaskList } from './task-list';

type Tab = 'deadlines' | 'data' | 'tasks';
const PAGE_SIZE = 25;

/**
 * «Строки і контроль даних» (`/hr-control`): шапка з часом нічної перевірки й кнопкою «Перевірити зараз», плитки, вкладки «Строки»
 * (таблиця з кроками 30·14·7 і задачею), «Помилки даних» (групи за правилами з розгортанням до задач) і «Задачі».
 */
@Component({
  selector: 'app-hr-control-home',
  imports: [
    UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiStatusBadge, UiEmptyState, RouterLink, TranslocoPipe, KyivDatePipe, HasPermissionDirective, ControlTaskList,
  ],
  template: `
    <ui-page-header [title]="'hrControl.title' | transloco" [subtitle]="'hrControl.subtitle' | transloco">
      <span class="mute small" data-test="last-check">
        @if (lastCheckAt(); as at) { {{ 'hrControl.lastCheck' | transloco: { at: (at | kyivDate: true) } }} } @else { {{ 'hrControl.noCheck' | transloco }} }
      </span>
      <button *hasPermission="perms.dataCheckRun" uiButton variant="primary" type="button" [disabled]="running()" (click)="runCheck()" data-test="run-check">
        {{ (running() ? 'hrControl.running' : 'hrControl.runNow') | transloco }}
      </button>
    </ui-page-header>

    @if (off()) {
      <ui-empty-state icon="info" [title]="'hrControl.off.title' | transloco" [description]="'hrControl.off.text' | transloco" data-test="control-off" />
    } @else {
      <div class="tiles" data-test="tiles">
        @if (canDeadlines()) {
          <div class="tile" data-test="tile-deadlines"><span class="l">{{ 'hrControl.tiles.deadlines' | transloco }}</span><span class="n">{{ deadlineTotal() }}</span>
            <span class="s">{{ 'hrControl.tiles.deadlinesOverdue' | transloco }}: {{ deadlineOverdue() }}</span></div>
        }
        @if (canData()) {
          <div class="tile" data-test="tile-data"><span class="l">{{ 'hrControl.tiles.dataOpen' | transloco }}</span><span class="n">{{ dataTotal() }}</span>
            <span class="s">{{ 'hrControl.tiles.dataOverdue' | transloco }}: {{ dataOverdue() }}</span></div>
        }
        @if (summary(); as s) {
          <div class="tile" data-test="tile-requests"><span class="l">{{ 'hrControl.tiles.requestsOverdue' | transloco }}</span><span class="n">{{ num(s.overdueRequests) }}</span></div>
        }
      </div>

      <div class="tabs" role="tablist" [attr.aria-label]="'hrControl.tabs.label' | transloco">
        @for (t of tabs(); track t) {
          <button type="button" class="tab" role="tab" [attr.aria-selected]="tab() === t" (click)="tab.set(t)" [attr.data-test]="'tab-' + t">{{ 'hrControl.tabs.' + t | transloco }}</button>
        }
      </div>

      @switch (tab()) {
        @case ('deadlines') {
          <div class="filters">
            <ui-form-field #k [label]="'hrControl.filters.kind' | transloco">
              <select [id]="k.controlId" (change)="setDeadlineFilter('kind', $any($event.target).value)" data-test="filter-kind">
                <option value="">{{ 'hrControl.filters.any' | transloco }}</option>
                @for (kind of kinds; track kind) { <option [value]="kind">{{ kindNames()[kind] ?? kind }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #d [label]="'hrControl.filters.days' | transloco">
              <select [id]="d.controlId" (change)="setDeadlineFilter('days', $any($event.target).value)" data-test="filter-days">
                <option value="30">{{ 'hrControl.filters.days30' | transloco }}</option>
                <option value="60">{{ 'hrControl.filters.days60' | transloco }}</option>
                <option value="90">{{ 'hrControl.filters.days90' | transloco }}</option>
              </select>
            </ui-form-field>
            <ui-form-field #st [label]="'hrControl.filters.status' | transloco">
              <select [id]="st.controlId" (change)="setDeadlineFilter('status', $any($event.target).value)" data-test="filter-deadline-status">
                <option value="">{{ 'hrControl.filters.any' | transloco }}</option>
                @for (s of deadlineStatuses; track s) { <option [value]="s">{{ 'hrControl.deadlineStatus.' + s | transloco }}</option> }
              </select>
            </ui-form-field>
          </div>
          <ui-data-table
            [caption]="'hrControl.tabs.deadlines' | transloco" [columns]="deadlineColumns" [rows]="deadlines()" [hasMore]="nextCursor() !== null"
            [loading]="loading()" [clickable]="false" [emptyTitle]="'hrControl.empty' | transloco" [emptyDescription]="'hrControl.emptyText' | transloco"
            [loadMoreLabel]="'hrControl.more' | transloco" [loadingLabel]="'app.loading' | transloco" (loadMore)="loadDeadlines(false)">
            <ng-template uiCell="kindName" let-row>
              <strong data-test="deadline-kind">{{ $any(row).kindName }}</strong>
              @if ($any(row).status !== 'active') { <span class="chip" [class.bad]="$any(row).status === 'expired'">{{ 'hrControl.deadlineStatus.' + $any(row).status | transloco }}</span> }
            </ng-template>
            <ng-template uiCell="personName" let-row>
              @if ($any(row).personName) { <strong>{{ $any(row).personName }}</strong><div class="mute small">{{ $any(row).positionName }} · {{ $any(row).departmentName }}</div> } @else { <span class="mute">—</span> }
            </ng-template>
            <ng-template uiCell="dueOn" let-row><span class="ui-mono">{{ $any(row).dueOn | kyivDate }}</span></ng-template>
            <ng-template uiCell="daysLeft" let-row>
              <ui-status-badge [tone]="tone(row)" data-test="deadline-left">{{ leftLabel(row) }}</ui-status-badge>
            </ng-template>
            <ng-template uiCell="steps" let-row>
              <span class="chips" data-test="deadline-steps">
                @for (th of thresholds(row); track th) {
                  <span class="chip" [class.ok]="state(row, th) === 'sent'" [class.pending]="state(row, th) === 'pending'" [attr.data-state]="state(row, th)"
                        [attr.title]="'hrControl.stepState.' + state(row, th) | transloco">{{ th }}</span>
                }
              </span>
            </ng-template>
            <ng-template uiCell="taskId" let-row>
              @if ($any(row).taskId) {
                <a [routerLink]="['/hr-control/tasks', $any(row).taskId]" data-test="deadline-task">{{ 'hrControl.taskStatus.' + ($any(row).taskStatus ?? 'open') | transloco }}</a>
              } @else { <span class="mute">—</span> }
            </ng-template>
          </ui-data-table>
        }
        @case ('data') {
          @if (dataGroups().length === 0) {
            <ui-empty-state icon="info" [title]="'hrControl.dataGroups.empty' | transloco" [description]="'hrControl.dataGroups.emptyText' | transloco" data-test="data-empty" />
          } @else {
            <div class="stack" data-test="data-groups">
              @for (g of dataGroups(); track g.kind) {
                <section class="card" [attr.data-rule]="g.kind">
                  <div class="row">
                    <h2 class="grow" data-test="group-name">{{ g.name }}</h2>
                    <span class="chip" data-test="group-count">{{ num(g.count) }}</span>
                    @if (num(g.overdue) > 0) { <ui-status-badge tone="bad">{{ 'hrControl.overdue' | transloco }}: {{ num(g.overdue) }}</ui-status-badge> }
                    <button uiButton size="sm" type="button" (click)="toggleGroup(g.kind)" [attr.aria-expanded]="expanded() === g.kind" data-test="group-toggle">
                      {{ (expanded() === g.kind ? 'hrControl.dataGroups.collapse' : 'hrControl.dataGroups.expand') | transloco }}
                    </button>
                  </div>
                  @if (expanded() === g.kind) { <app-control-task-list [rule]="ruleOf(g.kind)" area="data" initialStatus="open" [filters]="false" (unavailable)="off.set(true)" /> }
                </section>
              }
            </div>
          }
        }
        @case ('tasks') { <app-control-task-list (unavailable)="off.set(true)" /> }
      }
    }
  `,
  styles: CONTROL_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HrControlHome implements OnInit {
  private readonly api = inject(HrControlService);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly toast = inject(UiToastService);
  private readonly features = inject(ControlFeatures);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);

  protected readonly perms = PERMISSIONS;
  protected readonly num = num;
  protected readonly kinds = DEADLINE_KINDS;
  protected readonly deadlineStatuses = ['active', 'expired', 'closed', 'superseded'];
  protected readonly summary = signal<HrControlSummaryDto | null>(null);
  protected readonly tab = signal<Tab>('deadlines');
  protected readonly off = signal(false);
  protected readonly running = signal(false);
  protected readonly deadlines = signal<HrControlDeadlineDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly expanded = signal<string | null>(null);
  private filters: { kind?: string; days: number; status?: string } = { days: 30 };
  private seq = 0;

  protected readonly canDeadlines = computed(() => this.auth.hasPermission(PERMISSIONS.deadlineHandle) && (this.summary()?.deadlinesEnabled ?? true));
  protected readonly canData = computed(() =>
    (this.auth.hasPermission(PERMISSIONS.dataCheckHandle) || this.auth.hasPermission(PERMISSIONS.dataCheckPay)) && (this.summary()?.dataCheckEnabled ?? true));
  protected readonly tabs = computed<Tab[]>(() => [...(this.canDeadlines() ? ['deadlines' as const] : []), ...(this.canData() ? ['data' as const] : []), 'tasks']);
  protected readonly dataGroups = computed(() => this.summary()?.dataTasks ?? []);
  protected readonly deadlineTotal = computed(() => this.sum(this.summary()?.deadlines, 'count'));
  protected readonly deadlineOverdue = computed(() => this.sum(this.summary()?.deadlines, 'overdue'));
  protected readonly dataTotal = computed(() => this.sum(this.summary()?.dataTasks, 'count'));
  protected readonly dataOverdue = computed(() => this.sum(this.summary()?.dataTasks, 'overdue'));
  protected readonly kindNames = computed(() => Object.fromEntries((this.summary()?.deadlines ?? []).map((d) => [d.kind, d.name])));
  protected readonly lastCheckAt = computed(() => {
    const s = this.summary();
    return s?.lastDataCheck?.finishedAt ?? s?.lastDataCheck?.startedAt ?? s?.lastDeadlines?.finishedAt ?? s?.lastDeadlines?.startedAt ?? null;
  });

  protected readonly deadlineColumns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`hrControl.columns.${k}`);
    return [
      { key: 'kindName', header: t('what') }, { key: 'personName', header: t('person') }, { key: 'dueOn', header: t('date'), mono: true },
      { key: 'daysLeft', header: t('left') }, { key: 'steps', header: t('steps') }, { key: 'taskId', header: t('task') },
    ];
  })();

  ngOnInit(): void {
    this.loadSummary();
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.loadSummary());
    if (!this.auth.hasPermission(PERMISSIONS.deadlineHandle)) this.tab.set(this.auth.hasPermission(PERMISSIONS.dataCheckHandle) ? 'data' : 'tasks');
    else this.loadDeadlines(true);
  }

  private sum(rows: HrControlKindCountDto[] | undefined, key: 'count' | 'overdue'): number {
    return (rows ?? []).reduce((n, r) => n + num(r[key]), 0);
  }

  protected loadSummary(): void {
    this.api.getHrControlSummary({}, quiet()).subscribe({
      next: (s) => this.summary.set(s),
      error: (e) => { if (e instanceof HttpErrorResponse && e.status === 404) { this.off.set(true); this.features.markOff(); } },
    });
  }

  protected setDeadlineFilter(key: 'kind' | 'days' | 'status', value: string): void {
    this.filters = { ...this.filters, [key]: key === 'days' ? Number(value) : (value || undefined) };
    this.loadDeadlines(true);
  }

  protected loadDeadlines(reset: boolean): void {
    if (this.loading() && !reset) return;
    const seq = ++this.seq;
    this.loading.set(true);
    const f = this.filters;
    this.api.listHrControlDeadlines({
      kind: f.kind, days: f.days, status: f.status, cursor: reset ? undefined : (this.nextCursor() ?? undefined), limit: PAGE_SIZE,
    }, quiet()).subscribe({
      next: (page) => {
        if (seq !== this.seq) return;
        this.deadlines.update((r) => (reset ? page.items : [...r, ...page.items]));
        this.nextCursor.set(page.nextCursor ?? null);
        this.loading.set(false);
      },
      error: (e) => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true);
      },
    });
  }

  protected runCheck(): void {
    this.running.set(true);
    this.api.runHrDataCheck({}).subscribe({
      next: (r) => {
        this.running.set(false);
        this.toast.success(this.i18n.translate('hrControl.runDone', { n: num(r.changes) }));
        this.loadSummary();
        this.expanded.set(null);
      },
      // 429 «не частіше ніж раз на 10 хвилин»: toast показує error-interceptor.
      error: () => this.running.set(false),
    });
  }

  protected toggleGroup(kind: string): void { this.expanded.update((e) => (e === kind ? null : kind)); }
  protected ruleOf = (kind: string) => (kind.startsWith('data.') ? kind.slice(5) : kind);
  protected tone = (d: HrControlDeadlineDto) => (d.status === 'expired' ? 'bad' : daysTone(num(d.daysLeft)));
  protected leftLabel(d: HrControlDeadlineDto): string {
    const n = num(d.daysLeft);
    return n < 0 ? this.i18n.translate('hrControl.daysOverdue', { n: -n }) : n === 0 ? this.i18n.translate('hrControl.daysToday') : this.i18n.translate('hrControl.days', { n });
  }
  protected thresholds = (d: HrControlDeadlineDto) => thresholdsOf(d.steps);
  protected state = (d: HrControlDeadlineDto, th: number) => stepState(d.steps, th);
}
