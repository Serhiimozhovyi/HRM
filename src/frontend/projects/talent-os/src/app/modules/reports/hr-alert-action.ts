import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrMetricAlertDto, ReportsService } from 'api';
import { UiButton, UiStatusBadge, UiToastService } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ManagerInbox, num } from '../manager/manager-common';

const quiet = () => new HttpContext().set(SILENT_ERRORS, true);
const status = (e: unknown) => (e instanceof HttpErrorResponse ? e.status : 0);

/** Місяць алерту `YYYY-MM-DD` (перше число) → «12.2026». */
export function alertMonth(month: string): string {
  const [y, m] = month.split('-');
  return `${m}.${y}`;
}

/** Алерт окладів: агрегат (кількість), а не суми. */
export const PAY_ALERT = 'below-salary-range';
/** Алерт ФОП: відсоток понад бюджет місяця, без сум. */
export const PAYROLL_ALERT = 'payroll-over-budget';

/**
 * Панель алерту HR-метрики (F-110, F-303, F-304): показник, період, поріг, значення й основа розрахунку з `getHrMetricAlert`.
 * «Узяти до відома» — лише за правом (`canAcknowledge`) і для нового алерту; успіх оновлює чергу, «Вхідні» й лічильник меню.
 * Збій чи конфлікт не дає локального успіху: конфлікт перечитує алерт і малює серверний стан.
 */
@Component({
  selector: 'app-hr-alert',
  imports: [RouterLink, TranslocoPipe, UiButton, UiStatusBadge, KyivDatePipe],
  template: `
    <div class="act" data-test="alert-panel">
      @if (state() === 'loading') {
        <div class="skel" aria-hidden="true" data-test="alert-loading"><span></span><span></span><span></span></div>
      } @else if (state() === 'forbidden') {
        <p class="ui-mute" data-test="alert-forbidden">{{ 'reports.hrMetrics.alerts.forbidden' | transloco }}</p>
      } @else if (state() === 'error') {
        <p class="err" role="alert">{{ 'reports.hrMetrics.alerts.loadError' | transloco }}</p>
        <button uiButton size="sm" type="button" (click)="load()" data-test="alert-retry">{{ 'home.queue.common.retry' | transloco }}</button>
      } @else if (alert(); as a) {
        <dl data-test="alert-facts">
          <dt>{{ 'reports.hrMetrics.alerts.metric' | transloco }}</dt><dd data-test="alert-metric">{{ a.title }}</dd>
          <dt>{{ 'reports.hrMetrics.alerts.subject' | transloco }}</dt><dd>{{ a.subject.label }}@if (a.subject.enterpriseLabel && a.subject.enterpriseLabel !== a.subject.label) { · {{ a.subject.enterpriseLabel }} }</dd>
          <dt>{{ 'reports.hrMetrics.alerts.period' | transloco }}</dt><dd class="ui-mono" data-test="alert-period">{{ month(a.month) }}</dd>
          <dt>{{ 'reports.hrMetrics.alerts.threshold' | transloco }}</dt><dd class="ui-mono" data-test="alert-threshold">{{ fmt(a.threshold) }}</dd>
          <dt>{{ 'reports.hrMetrics.alerts.value' | transloco }}</dt>
          <dd class="ui-mono" data-test="alert-value">{{ fmt(a.value) }}@if (a.code === pay) { <span class="ui-mute"> {{ 'reports.hrMetrics.alerts.payAggregate' | transloco }}</span> }
            @if (a.code === payroll) { <span class="ui-mute"> {{ 'reports.hrMetrics.alerts.overBudget' | transloco }}</span> }</dd>
          <dt>{{ 'reports.hrMetrics.alerts.basis' | transloco }}</dt>
          <dd data-test="alert-basis">
            @if (a.function) { {{ a.function }} } @else { <span class="ui-mute" data-test="alert-basis-none">{{ 'reports.hrMetrics.alerts.basisNone' | transloco }}</span> }
          </dd>
          <dt>{{ 'reports.hrMetrics.alerts.seen' | transloco }}</dt><dd>{{ a.firstSeenOn | kyivDate }} – {{ a.lastSeenOn | kyivDate }}</dd>
          <dt>{{ 'reports.hrMetrics.alerts.status' | transloco }}</dt>
          <dd><ui-status-badge [tone]="a.status === 'open' ? 'warn' : 'neutral'" data-test="alert-status">{{ 'reports.hrMetrics.alerts.statuses.' + a.status | transloco }}</ui-status-badge></dd>
        </dl>
        @if (a.code === payroll) {
          <a routerLink="/payroll" [queryParams]="{ month: a.month.slice(0, 7), department: a.subject.id }" data-test="alert-payroll">{{ 'reports.hrMetrics.alerts.openPayroll' | transloco }}</a>
        }
        @if (a.status === 'open' && a.canAcknowledge) {
          @if (confirming()) {
            <p class="q">{{ 'reports.hrMetrics.alerts.acknowledge.confirm' | transloco }}</p>
            <div class="row">
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="acknowledge()" data-test="alert-ack-confirm">{{ 'reports.hrMetrics.alerts.acknowledge.button' | transloco }}</button>
              <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
            </div>
          } @else {
            <button uiButton variant="primary" type="button" (click)="confirming.set(true)" data-test="alert-ack">{{ 'reports.hrMetrics.alerts.acknowledge.button' | transloco }}</button>
          }
        } @else if (a.status === 'open') {
          <p class="ui-mute" data-test="alert-read-only">{{ 'reports.hrMetrics.alerts.readOnly' | transloco }}</p>
        }
        @if (failed(); as f) { <p class="err" role="alert" data-test="alert-ack-error">{{ 'reports.hrMetrics.alerts.errors.' + f | transloco }}</p> }
      }
    </div>
  `,
  styles: `.act { display: flex; flex-direction: column; gap: 10px; font-size: 13px; } .row { display: flex; gap: 8px; } .q, p { margin: 0; }
    dl { display: grid; grid-template-columns: 160px 1fr; gap: 6px 12px; margin: 0; } dt { color: var(--ui-mute); } dd { margin: 0; }
    .err { color: var(--ui-bad); }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 28px; background: var(--ui-bg-2); border-radius: var(--ui-r); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HrAlertAction {
  readonly alertId = input.required<string>();
  readonly done = output<void>();
  /** Стан змінився деінде (конфлікт): черга перечитується, панель лишається на серверному стані. */
  readonly kept = output<void>();
  private readonly api = inject(ReportsService);
  private readonly inbox = inject(ManagerInbox);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly pay = PAY_ALERT;
  protected readonly payroll = PAYROLL_ALERT;
  protected readonly month = alertMonth;
  protected readonly state = signal<'loading' | 'ready' | 'error' | 'forbidden'>('loading');
  protected readonly alert = signal<HrMetricAlertDto | null>(null);
  protected readonly confirming = signal(false);
  protected readonly busy = signal(false);
  protected readonly failed = signal<'conflict' | 'error' | null>(null);
  private seq = 0;

  constructor() {
    effect(() => { this.alertId(); untracked(() => this.load()); });
  }

  protected fmt(v: number | string): string {
    return new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 }).format(num(v));
  }

  load(): void {
    const id = this.alertId();
    const at = ++this.seq;
    this.state.set('loading');
    this.busy.set(false);
    this.confirming.set(false);
    this.failed.set(null);
    this.api.getHrMetricAlert({ id }, quiet()).subscribe({
      next: (a) => { if (at === this.seq) { this.alert.set(a); this.state.set('ready'); } },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        // Поза областю чи без права — жодних даних із попереднього алерту.
        this.alert.set(null);
        this.state.set(status(e) === 403 || status(e) === 404 ? 'forbidden' : 'error');
      },
    });
  }

  protected acknowledge(): void {
    const a = this.alert();
    if (this.busy() || !a) return;
    const at = this.seq;
    this.busy.set(true);
    this.failed.set(null);
    this.api.acknowledgeHrMetricAlert({ id: a.id, body: { version: a.version } }, quiet()).subscribe({
      next: (now) => {
        // Успіх на сервері оновлює «Вхідні» й чергу, навіть якщо панель уже на іншому алерті.
        void this.inbox.refresh();
        if (at !== this.seq) { this.kept.emit(); return; }
        this.busy.set(false); this.confirming.set(false);
        this.alert.set(now);
        this.toast.success(this.i18n.translate('reports.hrMetrics.alerts.acknowledge.done'));
        this.done.emit();
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.busy.set(false); this.confirming.set(false);
        if (status(e) !== 409) { this.failed.set('error'); return; }
        // Конфлікт: стан змінився деінде — перечитуємо й малюємо серверний, черга й «Вхідні» теж перечитуються.
        this.failed.set('conflict');
        void this.inbox.refresh();
        this.kept.emit();
        this.api.getHrMetricAlert({ id: a.id }, quiet()).subscribe({
          next: (fresh) => { if (at === this.seq) this.alert.set(fresh); },
          error: (err: unknown) => {
            if (at !== this.seq) return;
            this.failed.set(null);
            this.alert.set(null);
            // Поза областю — без старих даних; інший збій — стан помилки з повтором, а не застарілий «Новий».
            this.state.set(status(err) === 403 || status(err) === 404 ? 'forbidden' : 'error');
          },
        });
      },
    });
  }
}
