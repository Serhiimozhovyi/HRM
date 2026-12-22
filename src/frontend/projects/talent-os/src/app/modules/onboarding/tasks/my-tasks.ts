import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OnboardingService, QueueTaskDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { listState } from '../../../core/list-state';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { ONBOARDING_STYLES, TASK_STATUS_TONE } from '../common';
import { CompleteDialog } from '../dialogs/complete-dialog';
import { DocumentDialog } from '../dialogs/document-dialog';
import { OnboardingFeatures } from '../onboarding-features';

const PAGE_SIZE = 25;

/**
 * «Мої задачі» виконавця (ІТ, АГВ, кадровик): черга з SLA. Видно мінімум: ПІБ, посаду, підрозділ, дату виходу,
 * робочий email і саму задачу — без особистого email, анкет і чужих коментарів.
 */
@Component({
  selector: 'app-onboarding-my-tasks',
  imports: [UiPageHeader, UiDataTable, UiCell, UiButton, UiFormField, UiStatusBadge, UiEmptyState, TranslocoPipe, KyivDatePipe, CompleteDialog, DocumentDialog],
  template: `
    <ui-page-header [title]="'onboarding.tasks.title' | transloco" [subtitle]="'onboarding.tasks.subtitle' | transloco" />
    @if (!features.moduleOn()) {
      <ui-empty-state icon="info" [title]="'onboarding.off.title' | transloco" [description]="'onboarding.off.text' | transloco" />
    } @else {
      <div class="filters">
        <ui-form-field #st [label]="'onboarding.list.status' | transloco">
          <select [id]="st.controlId" (change)="setStatus($any($event.target).value)" data-test="tasks-status">
            <option value="open" [selected]="ls.v('status') === 'open'">{{ 'onboarding.tasks.open' | transloco }}</option>
            <option value="done" [selected]="ls.v('status') === 'done'">{{ 'onboarding.tasks.done' | transloco }}</option>
          </select>
        </ui-form-field>
        <label class="check"><input type="checkbox" [checked]="ls.flag('overdue')" (change)="setOverdue($any($event.target).checked)" data-test="tasks-overdue" /> {{ 'onboarding.list.overdueOnly' | transloco }}</label>
      </div>
      <ui-data-table [caption]="'onboarding.tasks.title' | transloco" [columns]="columns" [rows]="rows()" [hasMore]="nextCursor() !== null" [loading]="loading()"
                     [emptyTitle]="'onboarding.tasks.empty' | transloco" [emptyDescription]="'onboarding.tasks.emptyText' | transloco"
                     [loadMoreLabel]="'onboarding.list.more' | transloco" [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)">
        <ng-template uiCell="title" let-row>
          <strong>{{ $any(row).title }}</strong>
          @if ($any(row).description) { <div class="ui-mute">{{ $any(row).description }}</div> }
          @if ($any(row).comment) { <div class="ui-mute">{{ $any(row).comment }}</div> }
        </ng-template>
        <ng-template uiCell="process" let-row>
          <span class="chip" [attr.data-test]="'queue-process-' + processOf($any(row))">{{ 'onboarding.tasks.process.' + processOf($any(row)) | transloco }}</span>
        </ng-template>
        <ng-template uiCell="newcomerName" let-row>{{ $any(row).newcomerName }}<div class="ui-mute">{{ $any(row).positionName }}</div></ng-template>
        <ng-template uiCell="startDate" let-row>{{ dateOf($any(row)) ? (dateOf($any(row)) | kyivDate) : '—' }}</ng-template>
        <ng-template uiCell="workEmail" let-row>{{ $any(row).workEmail || '—' }}</ng-template>
        <ng-template uiCell="dueDate" let-row>
          {{ $any(row).dueDate ? ($any(row).dueDate | kyivDate) : '—' }}
          @if ($any(row).overdue) { <ui-status-badge tone="bad">{{ 'onboarding.overdue' | transloco }}</ui-status-badge> }
        </ng-template>
        <ng-template uiCell="status" let-row>
          <ui-status-badge [tone]="tone($any(row).status)">{{ 'onboarding.taskStatus.' + $any(row).status | transloco }}</ui-status-badge>
        </ng-template>
        <ng-template uiCell="actions" let-row>
          @if ($any(row).status === 'open') {
            <button uiButton size="sm" variant="primary" type="button" (click)="completing.set($any(row))" data-test="queue-complete">{{ 'onboarding.task.complete' | transloco }}</button>
          }
          @if ($any(row).documentMissing) {
            <button uiButton size="sm" type="button" (click)="documenting.set($any(row))" data-test="queue-document-add">{{ 'onboarding.document.add' | transloco }}</button>
          }
        </ng-template>
      </ui-data-table>
    }
    @if (completing(); as t) {
      <app-complete-dialog [taskId]="t.taskId" [title]="t.title" [category]="t.category" [documentRequired]="t.documentRequired" [workEmail]="t.workEmail" (done)="onDone()" (closed)="completing.set(null)" />
    }
    @if (documenting(); as t) {
      <app-document-dialog [taskId]="t.taskId" [title]="t.title" (done)="onDocument()" (closed)="documenting.set(null)" />
    }
  `,
  styles: ONBOARDING_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyTasks implements OnInit {
  private readonly api = inject(OnboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  protected readonly features = inject(OnboardingFeatures);

  protected readonly rows = signal<QueueTaskDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly completing = signal<QueueTaskDto | null>(null);
  protected readonly documenting = signal<QueueTaskDto | null>(null);
  /** Фільтри й довжина черги — в адресі (`?status=done&overdue=1&pg=2`). */
  protected readonly ls = listState('onboarding-tasks', { status: 'open' });

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`onboarding.tasks.columns.${k}`);
    return [
      { key: 'title', header: t('task') }, { key: 'process', header: t('process') }, { key: 'newcomerName', header: t('newcomer') }, { key: 'departmentName', header: t('department') },
      { key: 'startDate', header: t('start'), mono: true }, { key: 'workEmail', header: t('workEmail') }, { key: 'dueDate', header: t('due'), mono: true },
      { key: 'status', header: t('status') }, { key: 'actions', header: '' },
    ];
  })();

  ngOnInit(): void {
    void this.features.load();
    this.load(true);
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load(true));
  }

  protected tone = (s: string) => TASK_STATUS_TONE[s] ?? 'neutral';
  /** Процес задачі: адаптація (за замовчуванням) чи звільнення. */
  protected processOf = (r: QueueTaskDto): string => (r.process === 'offboarding' ? 'offboarding' : 'onboarding');
  /** Дата виходу для адаптації, останній день для звільнення. */
  protected dateOf = (r: QueueTaskDto): string | null | undefined => (this.processOf(r) === 'offboarding' ? r.lastDay : r.startDate);
  protected setStatus(v: string): void { this.ls.set({ status: v }); this.load(true); }
  protected setOverdue(v: boolean): void { this.ls.set({ overdue: v }); this.load(true); }

  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    this.loading.set(true);
    const cursor = reset ? undefined : (this.nextCursor() ?? undefined);
    this.api.listOnboardingTasks({
      scope: 'mine', status: this.ls.v('status'), overdue: this.ls.flag('overdue') ? true : undefined, cursor, limit: PAGE_SIZE,
    }).subscribe({
      next: (p) => {
        this.rows.update((r) => (reset ? p.items : [...r, ...p.items]));
        this.nextCursor.set(p.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(reset, !!p.nextCursor)) this.load(false);
      },
      error: (e) => { this.loading.set(false); if (e?.status === 404) void this.features.refresh(); },
    });
  }

  protected onDocument(): void {
    this.documenting.set(null);
    this.toast.success(this.i18n.translate('onboarding.document.saved'));
    this.load(true);
  }

  protected onDone(): void {
    this.completing.set(null);
    this.toast.success(this.i18n.translate('onboarding.task.completed'));
    this.load(true);
  }
}
