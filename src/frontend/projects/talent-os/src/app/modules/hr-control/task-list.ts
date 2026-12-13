import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrControlService, HrControlTaskItemDto, HrControlTaskPage, MilitaryService } from 'api';
import { Observable } from 'rxjs';
import { UiCell, UiColumn, UiDataTable, UiFormField, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { RealtimeService } from '../../core/realtime/realtime.service';
import { CONTROL_STYLES, TASK_STATUSES, TASK_TONE, quiet } from './control-common';

const PAGE_SIZE = 25;

/**
 * Список задач: строки й помилки даних (`/hr-control/tasks`) або військовий облік (`/military/tasks`). Фіксовані `area` і `rule` дозволяють
 * показати групу помилок одного правила; без них є фільтри за типом, станом і «лише мої».
 */
@Component({
  selector: 'app-control-task-list',
  imports: [UiDataTable, UiCell, UiFormField, UiStatusBadge, TranslocoPipe, KyivDatePipe],
  template: `
    @if (filters()) {
      <div class="filters">
        @if (!military()) {
          <ui-form-field #ar [label]="'hrControl.filters.area' | transloco">
            <select [id]="ar.controlId" (change)="setFilter('area', $any($event.target).value)" data-test="filter-area">
              <option value="">{{ 'hrControl.filters.any' | transloco }}</option>
              <option value="deadline" [selected]="ls.v('t_area') === 'deadline'">{{ 'hrControl.areas.deadline' | transloco }}</option>
              <option value="data" [selected]="ls.v('t_area') === 'data'">{{ 'hrControl.areas.data' | transloco }}</option>
            </select>
          </ui-form-field>
        }
        <ui-form-field #st [label]="'hrControl.filters.status' | transloco">
          <select [id]="st.controlId" (change)="setFilter('status', $any($event.target).value)" data-test="filter-status">
            <option value="">{{ 'hrControl.filters.any' | transloco }}</option>
            @for (s of statuses; track s) { <option [value]="s" [selected]="s === status">{{ 'hrControl.taskStatus.' + s | transloco }}</option> }
          </select>
        </ui-form-field>
        <label class="check"><input type="checkbox" [checked]="ls.flag('t_mine')" (change)="setMine($any($event.target).checked)" data-test="filter-mine" /> {{ 'hrControl.filters.mine' | transloco }}</label>
      </div>
    }
    <ui-data-table
      [caption]="'hrControl.tabs.tasks' | transloco" [columns]="columns" [rows]="rows()" [hasMore]="nextCursor() !== null"
      [loading]="loading()" [clickable]="true" rowKey="id" [emptyTitle]="(military() ? 'military.tasks.empty' : 'hrControl.empty') | transloco"
      [emptyDescription]="(military() ? 'military.tasks.emptyText' : 'hrControl.emptyText') | transloco" [loadMoreLabel]="'hrControl.more' | transloco"
      [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)" (rowActivate)="open($any($event))">
      <ng-template uiCell="kindName" let-row>
        <strong data-test="task-kind">{{ $any(row).kindName }}</strong>
        @if ($any(row).stage) { <span class="chip" data-test="task-stage">{{ 'hrControl.stages.' + $any(row).stage | transloco }}</span> }
      </ng-template>
      <ng-template uiCell="personName" let-row>
        @if ($any(row).personName) { <strong>{{ $any(row).personName }}</strong><div class="mute small">{{ $any(row).positionName }}</div> } @else { <span class="mute">—</span> }
      </ng-template>
      <ng-template uiCell="departmentName" let-row>{{ $any(row).departmentName ?? '—' }}</ng-template>
      <ng-template uiCell="dueOn" let-row>
        @if ($any(row).dueOn) { <span class="ui-mono">{{ $any(row).dueOn | kyivDate }}</span> } @else { <span class="mute">—</span> }
      </ng-template>
      <ng-template uiCell="status" let-row>
        <ui-status-badge [tone]="tone($any(row).status)" data-test="task-status">{{ 'hrControl.taskStatus.' + $any(row).status | transloco }}</ui-status-badge>
      </ng-template>
      <ng-template uiCell="assigneeName" let-row>
        @if ($any(row).assigneeName) { {{ $any(row).mine ? ('hrControl.tasks.mine' | transloco) : $any(row).assigneeName }} } @else { <span class="mute">—</span> }
      </ng-template>
    </ui-data-table>
  `,
  styles: `${CONTROL_STYLES} .check { display: flex; gap: 6px; align-items: center; font-size: 13px; padding-bottom: 8px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ControlTaskList implements OnInit {
  private readonly control = inject(HrControlService);
  private readonly militaryApi = inject(MilitaryService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);

  /** Фільтри й довжина списку — в адресі з префіксом `t_` (не змішуються з фільтрами вкладок сторінки-господаря). */
  protected readonly ls = listState('control-tasks', {}, 't_pg');

  readonly military = input(false);
  readonly area = input<string | undefined>(undefined);
  readonly rule = input<string | undefined>(undefined);
  /** Початковий фільтр стану (для групи помилок — лише відкриті). */
  readonly initialStatus = input<string>('');
  readonly filters = input(true);
  /** 404 (функцію вимкнено). */
  readonly unavailable = output<void>();

  protected readonly statuses = TASK_STATUSES;
  protected status = '';
  protected readonly rows = signal<HrControlTaskItemDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  private extra: { area?: string; status?: string; mine?: boolean } = {};
  private seq = 0;

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`hrControl.columns.${k}`);
    return [
      { key: 'kindName', header: t('task') }, { key: 'personName', header: t('person') }, { key: 'departmentName', header: t('department') },
      { key: 'dueOn', header: t('due'), mono: true }, { key: 'status', header: t('status') }, { key: 'assigneeName', header: t('assignee') },
    ];
  })();

  ngOnInit(): void {
    // групи помилок (фільтрів немає, правило й область задані входами) адреси не читають і не пишуть
    if (!this.filters()) this.ls.disable();
    const urlStatus = this.ls.v('t_status');
    this.status = urlStatus === '*' ? '' : urlStatus || this.initialStatus();
    this.extra = { status: this.status || undefined, area: this.ls.v('t_area') || undefined, mine: this.ls.flag('t_mine') || undefined };
    this.load(true);
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load(true));
  }

  protected tone = (s: string) => TASK_TONE[s] ?? 'neutral';

  protected setFilter(key: 'area' | 'status', value: string): void {
    this.extra = { ...this.extra, [key]: value || undefined };
    this.ls.set({ ['t_' + key]: key === 'status' && !value && this.initialStatus() ? '*' : value });
    this.load(true);
  }

  protected setMine(on: boolean): void {
    this.extra = { ...this.extra, mine: on || undefined };
    this.ls.set({ t_mine: on });
    this.load(true);
  }

  /** Keyset-пагінація; `reset` — з першої сторінки. */
  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    const seq = ++this.seq;
    this.loading.set(true);
    const cursor = reset ? undefined : (this.nextCursor() ?? undefined);
    const e = this.extra;
    const call: Observable<HrControlTaskPage> = this.military()
      ? this.militaryApi.listMilitaryTasks({ status: e.status, mine: e.mine, cursor, limit: PAGE_SIZE }, quiet())
      : this.control.listHrControlTasks({ area: this.area() ?? e.area, rule: this.rule(), status: e.status, mine: e.mine, cursor, limit: PAGE_SIZE }, quiet());
    call.subscribe({
      next: (page) => {
        if (seq !== this.seq) return;
        this.rows.update((r) => (reset ? page.items : [...r, ...page.items]));
        this.nextCursor.set(page.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(reset, !!page.nextCursor)) this.load(false);
      },
      error: (err) => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        if (err instanceof HttpErrorResponse && err.status === 404) this.unavailable.emit();
      },
    });
  }

  protected open(row: HrControlTaskItemDto): void {
    this.ls.opened(row.id);
    void this.router.navigate([this.military() ? '/military/tasks' : '/hr-control/tasks', row.id]);
  }
}
