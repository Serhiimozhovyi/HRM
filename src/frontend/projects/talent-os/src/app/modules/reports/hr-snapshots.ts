import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrSnapshotRunDto, ReportsService } from 'api';
import { UiBadgeTone, UiButton, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { quiet } from '../hr-control/control-common';
import { kyivToday } from '../manager/manager-common';
import { problemCode } from '../payroll/payroll-common';
import { Attempt } from '../veterans/veterans-desk';
import { alertMonth } from './hr-alert-action';
import { addMonths } from './hr-metrics-common';

const TONE: Record<string, UiBadgeTone> = { building: 'accent', open: 'ok', closed: 'neutral', failed: 'bad' };
const MONTHS_BACK = 36;

/** Знімки місяців для HR-метрик (`reports.snapshot.manage`): журнал побудов і перебудова місяця. Закритий місяць — лише з причиною й підтвердженням. */
@Component({
  selector: 'app-hr-snapshots',
  imports: [TranslocoPipe, KyivDatePipe, UiDrawer, UiDialog, UiButton, UiFormField, UiStatusBadge, UiEmptyState],
  template: `
    <ui-drawer [title]="'settingsValues.snapshots.title' | transloco" (closed)="closed.emit()">
      <p class="mute">{{ 'settingsValues.snapshots.text' | transloco }}</p>
      <form class="form" (submit)="$event.preventDefault(); ask()">
        <ui-form-field #m [label]="'settingsValues.snapshots.month' | transloco">
          <select [id]="m.controlId" (change)="month.set($any($event.target).value); error.set('')" data-test="snapshot-month">
            @for (x of months; track x) { <option [value]="x" [selected]="x === month()">{{ fmt(x) }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #r [label]="'settingsValues.snapshots.reason' | transloco" [required]="needsReason()" [hint]="'settingsValues.snapshots.reasonHint' | transloco"
                       [error]="submitted() && needsReason() && !reason().trim() ? ('app.required' | transloco) : ''">
          <textarea [id]="r.controlId" rows="2" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)" data-test="snapshot-reason"></textarea>
        </ui-form-field>
        @if (error()) { <p class="err" role="alert" data-test="snapshot-error">{{ error() }}</p> }
        <div><button uiButton variant="primary" type="submit" [disabled]="saving()" data-test="snapshot-rebuild">{{ 'settingsValues.snapshots.rebuild' | transloco }}</button></div>
      </form>
      <div class="row"><h2>{{ 'settingsValues.snapshots.history' | transloco }}</h2>
        <button uiButton size="sm" type="button" [disabled]="loading()" (click)="load(true)" data-test="snapshot-refresh">{{ 'settingsValues.snapshots.refresh' | transloco }}</button></div>
      @if (failure()) { <ui-empty-state [icon]="failure() === 'off' ? 'info' : 'alert'" [title]="'settingsValues.snapshots.' + failure() | transloco" data-test="snapshots-failure" /> }
      @else if (!loading() && !runs().length) { <p class="mute" data-test="snapshots-empty">{{ 'settingsValues.snapshots.empty' | transloco }}</p> }
      <ul>
        @for (x of runs(); track x.id) {
          <li data-test="snapshot-run">
            <div class="row"><strong>{{ fmt(x.month) }}</strong> <ui-status-badge [tone]="tone(x.status)">{{ 'settingsValues.snapshots.statuses.' + x.status | transloco }}</ui-status-badge></div>
            <div class="mute">{{ x.startedAt | kyivDate: true }}, {{ 'settingsValues.snapshots.triggers.' + x.trigger | transloco }}</div>
            @if (x.reason) { <div>{{ 'settingsValues.snapshots.reason' | transloco }}: {{ x.reason }}</div> }
            @if (x.errorCode) { <div class="err">{{ (x.errorCode === 'build_timeout' ? 'settingsValues.snapshots.timeout' : 'settingsValues.snapshots.failed') | transloco }}</div> }
            @for (a of x.approximate; track a) { <div class="mute">{{ 'settingsValues.snapshots.approximate' | transloco }}: {{ 'reports.hrMetrics.approximate.' + a | transloco }}</div> }
          </li>
        }
      </ul>
      @if (cursor()) { <button uiButton size="sm" type="button" [disabled]="loading()" (click)="load(false)">{{ 'settingsValues.snapshots.more' | transloco }}</button> }
    </ui-drawer>
    @if (confirming()) {
      <ui-dialog [title]="'settingsValues.snapshots.confirmTitle' | transloco: { month: fmt(month()) }" (closed)="confirming.set(false)">
        <p>{{ 'settingsValues.snapshots.confirmText' | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" (click)="rebuild()" data-test="snapshot-confirm">{{ 'settingsValues.snapshots.rebuild' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: `
    .form { display: flex; flex-direction: column; gap: 12px; margin: 12px 0 20px; } .row { display: flex; gap: 8px; align-items: center; justify-content: space-between; } h2 { font-size: 14px; margin: 0; }
    p { margin: 0; font-size: 13px; } .mute { color: var(--ui-mute); } .err { color: var(--ui-bad); } ul { list-style: none; margin: 8px 0; padding: 0; } li { border-top: 1px solid var(--ui-line); padding: 8px 0; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HrSnapshots implements OnInit {
  readonly closed = output<void>();
  private readonly api = inject(ReportsService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly attempt = new Attempt();
  protected readonly fmt = alertMonth;
  protected readonly months = Array.from({ length: MONTHS_BACK }, (_, i) => addMonths(kyivToday().slice(0, 7), -i));
  protected readonly month = signal(this.months[0]);
  protected readonly reason = signal('');
  protected readonly submitted = signal(false);
  protected readonly saving = signal(false);
  protected readonly confirming = signal(false);
  protected readonly error = signal('');
  protected readonly runs = signal<HrSnapshotRunDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(true);
  protected readonly failure = signal<'' | 'off' | 'error'>('');
  /** Місяці, про які сервер сам сказав, що вони закриті (журнал може бути завантажений не весь). */
  private readonly closedMonths = signal<readonly string[]>([]);
  protected readonly needsReason = computed(() => this.closedMonths().includes(this.month()) || this.runs().some((r) => r.month === this.month() && r.status === 'closed'));
  private seq = 0;

  ngOnInit(): void { this.load(true); }
  protected tone(s: string): UiBadgeTone { return TONE[s] ?? 'neutral'; }

  protected load(reset: boolean): void {
    const at = ++this.seq;
    const cursor = reset ? null : this.cursor();
    this.loading.set(true);
    this.failure.set('');
    this.api.listHrMetricSnapshots(cursor ? { cursor } : {}, quiet()).subscribe({
      next: (p) => { if (at !== this.seq) return; this.loading.set(false); this.runs.update((l) => (reset ? p.items : [...l, ...p.items])); this.cursor.set(p.nextCursor); },
      error: (e: unknown) => { if (at !== this.seq) return; this.loading.set(false); this.failure.set(problemCode(e) === 'feature_disabled' ? 'off' : 'error'); },
    });
  }

  protected ask(): void {
    this.submitted.set(true);
    if (this.saving() || (this.needsReason() && !this.reason().trim())) return;
    if (this.needsReason()) this.confirming.set(true); else this.rebuild();
  }

  protected rebuild(): void {
    if (this.saving()) return;
    this.confirming.set(false);
    this.saving.set(true);
    this.error.set('');
    const month = this.month();
    const body = { reason: this.reason().trim() || null };
    this.api.rebuildHrMetricSnapshot({ month, 'Idempotency-Key': this.attempt.keyFor({ month, ...body }), body }, quiet()).subscribe({
      next: () => {
        this.attempt.done();
        this.saving.set(false);
        this.submitted.set(false);
        this.reason.set('');
        this.toast.success(this.i18n.translate('settingsValues.snapshots.started'));
        this.load(true);
      },
      error: (e: unknown) => {
        this.saving.set(false);
        const code = problemCode(e);
        if (code === 'hr_snapshot_reason_required') this.closedMonths.update((l) => [...l, month]);
        const key = `settingsValues.snapshots.problems.${code}`;
        const own = code ? this.i18n.translate(key) : key;
        this.error.set(own !== key ? own : (e instanceof HttpErrorResponse && e.error?.title) || this.i18n.translate('errors.generic'));
      },
    });
  }
}
