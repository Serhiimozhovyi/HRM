import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningExchangeDto, LearningImportReportDto, LearningLmsStatusDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDialog, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ADMIN_STYLES, PagedList, errorTitle, quiet } from '../admin/admin-common';
import { AdminProblem } from '../admin/admin-parts';
import { LmsImport, reportOf } from './lms-import';
import { LmsPending } from './lms-pending';
import { LmsReport } from './lms-report';

/** «Обмін з LMS» (сюди ведуть сповіщення про збої запису): стан, оновлення чи файл, ручний запис на курси, журнал обмінів. Лише область «вся компанія». */
@Component({
  selector: 'app-lms',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiDataTable, UiCell, UiStatusBadge, UiDialog, AdminProblem, LmsImport, LmsPending, LmsReport],
  template: `
    @if (list.problem(); as p) { <app-admin-problem [kind]="p" [list]="list" /> }
    @else if (status(); as s) {
      <section class="block" data-test="lms-status">
        <div class="row">
          <p class="grow">{{ 'devAdmin.lms.adapter.' + s.adapter | transloco }}</p>
          @if (canPull()) { <button uiButton type="button" [disabled]="busy()" (click)="pull(false)" data-test="lms-pull">{{ (busy() ? 'devAdmin.lms.busy' : 'devAdmin.lms.pull') | transloco }}</button> }
          <button uiButton variant="primary" type="button" (click)="importing.set(true)" data-test="lms-open-import">{{ 'devAdmin.lms.import.open' | transloco }}</button>
        </div>
        @if (canPull()) { <p class="note">{{ (s.syncOn ? 'devAdmin.lms.syncOn' : 'devAdmin.lms.syncOff') | transloco }}</p> }
        @for (c of ['failed', 'noLearner'] ; track c) {
          @if (count(s, c) > 0) { <p class="warn" [attr.data-test]="'lms-' + c">{{ 'devAdmin.lms.' + c | transloco: { n: count(s, c) } }}</p> }
        }
        @if (report(); as r) { <app-lms-report [report]="r" /> }
      </section>
      <section class="block"><app-lms-pending [auto]="s.enrol" (changed)="reload()" /></section>
    }
    @else if (statusFailed()) { <app-admin-problem kind="error" [list]="{ load: retry }" /> }
    @if (!list.problem()) {
      <section class="block">
        <h3>{{ 'devAdmin.lms.journal.title' | transloco }}</h3>
        <ui-data-table [columns]="columns" [rows]="list.rows()" [caption]="'devAdmin.lms.journal.title' | transloco" [loading]="list.loading()" [hasMore]="!!list.cursor()"
                       [emptyTitle]="'devAdmin.lms.journal.empty' | transloco" (loadMore)="list.load(true)">
          <ng-template uiCell="startedAt" let-row>{{ row.startedAt | kyivDate: true }}</ng-template>
          <ng-template uiCell="kind" let-row>{{ 'devAdmin.lms.journal.kind.' + row.kind | transloco }}</ng-template>
          <ng-template uiCell="status" let-row><ui-status-badge [tone]="row.status === 'done' ? 'ok' : row.status === 'refused' ? 'warn' : 'neutral'">{{ 'devAdmin.lms.journal.st.' + row.status | transloco }}</ui-status-badge></ng-template>
          <ng-template uiCell="result" let-row>{{ result(row) }}</ng-template>
          <ng-template uiCell="act" let-row>
            @if (row.kind === 'export_pending' || row.kind === 'export_unenrol') { <button uiButton variant="ghost" size="sm" type="button" (click)="marking.set(row)" data-test="journal-mark">{{ 'devAdmin.lms.pending.markFile' | transloco }}</button> }
          </ng-template>
        </ui-data-table>
      </section>
    }
    @if (importing()) { <app-lms-import (closed)="importing.set(false)" (applied)="imported($event)" /> }
    @if (confirmPull(); as r) {
      <ui-dialog [title]="'devAdmin.lms.confirmTitle' | transloco" (closed)="confirmPull.set(null)">
        <p data-test="pull-confirm">{{ 'devAdmin.lms.confirmText' | transloco: { n: r.archived } }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="confirmPull.set(null)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="danger" type="button" [disabled]="busy()" (click)="pull(true)" data-test="pull-confirm-yes">{{ 'devAdmin.lms.confirmYes' | transloco }}</button>
      </ui-dialog>
    }
    @if (marking(); as m) {
      <ui-dialog [title]="'devAdmin.lms.pending.markTitle' | transloco" (closed)="marking.set(null)">
        <p>{{ 'devAdmin.lms.pending.markFileText' | transloco: { n: m.created } }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="marking.set(null)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy()" (click)="mark(m)" data-test="journal-mark-yes">{{ 'devAdmin.lms.pending.markFile' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: [ADMIN_STYLES, `.block { margin-bottom: 28px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; } .grow { flex: 1; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Lms implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly status = signal<LearningLmsStatusDto | null>(null);
  protected readonly statusFailed = signal(false);
  protected readonly retry = (): void => this.reload();
  protected readonly canPull = computed(() => !!this.status()?.pullCourses || !!this.status()?.pullCompletions);
  protected readonly importing = signal(false);
  protected readonly report = signal<LearningImportReportDto | null>(null);
  protected readonly confirmPull = signal<LearningImportReportDto | null>(null);
  protected readonly marking = signal<LearningExchangeDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly columns: UiColumn[] = ['startedAt', 'kind', 'status', 'result', 'act'].map((key) => ({ key, header: this.i18n.translate(`devAdmin.lms.journal.col.${key}`) }));
  protected readonly list = new PagedList<LearningExchangeDto>((cursor) => this.api.listLmsExchanges({ cursor }, quiet()));

  ngOnInit(): void { this.reload(); }

  protected reload(): void {
    this.list.load();
    this.api.getLmsStatus({}, quiet()).subscribe({ next: (s) => { this.status.set(s); this.statusFailed.set(false); }, error: () => this.statusFailed.set(true) });
  }

  protected count(s: LearningLmsStatusDto, key: string): number { return Number(s[key as 'failed' | 'noLearner']); }

  /** Лише ненульові лічильники; для вивантажень і позначок сервер рахує рядки в різних полях, тож підписи загальні. */
  protected result(e: LearningExchangeDto): string {
    const t = (k: string, n: unknown) => this.i18n.translate(`devAdmin.lms.journal.${k}`, { n });
    if (e.kind.startsWith('export_')) return t('rows', e.created);
    if (e.kind === 'mark_enrolled') return t('rows', e.updated);
    return (['created', 'updated', 'archived', 'restored', 'rejected'] as const).filter((k) => Number(e[k]) > 0).map((k) => t(k, e[k])).join(', ') || t('nothing', 0);
  }

  protected imported(r: LearningImportReportDto): void { this.importing.set(false); this.report.set(r); this.reload(); }

  protected pull(confirmArchive: boolean): void {
    if (this.busy()) return;
    this.busy.set(true);
    const settle = () => { this.busy.set(false); this.confirmPull.set(null); };
    this.api.pullLms({ confirmArchive }, quiet()).subscribe({
      next: (r) => { settle(); this.report.set(r); this.toast.success(this.i18n.translate('devAdmin.lms.pulled')); this.reload(); },
      error: (e: unknown) => {
        settle();
        const r = reportOf(e);
        if (r) this.confirmPull.set(r); else this.toast.error(errorTitle(e) ?? this.i18n.translate('devAdmin.failed'));
        this.reload();
      },
    });
  }

  protected mark(m: LearningExchangeDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    const settle = () => { this.busy.set(false); this.marking.set(null); this.status.set(null); this.reload(); }; // без стану черга ручного запису створюється заново
    this.api.markLmsEnrolmentsDone({ body: { exchangeId: m.id, ids: null, kind: null } }, quiet()).subscribe({
      next: (r) => { settle(); this.toast.success(this.i18n.translate('devAdmin.lms.pending.marked', { n: r.marked })); },
      error: (e: unknown) => { settle(); this.toast.error(errorTitle(e) ?? this.i18n.translate('devAdmin.failed')); },
    });
  }
}
