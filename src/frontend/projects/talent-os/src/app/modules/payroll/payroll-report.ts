import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CompensationService, PayrollFindingDto, PayrollReportDto, PayrollReportListItemDto } from 'api';
import { UiAiBadge, UiBadgeTone, UiButton, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { Observable } from 'rxjs';
import { AiAvailability } from '../../core/ai/ai-availability.service';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { CONTROL_STYLES, num, quiet } from '../hr-control/control-common';
import { monthLabel, problemCode, problemText, signedPercent, signedUah } from './payroll-common';

export const PAYROLL_AI_TYPE = 'compensation.payroll-analysis';
const SEVERITY_TONE: Record<string, UiBadgeTone> = { high: 'bad', medium: 'warn', low: 'neutral' };

/**
 * Місячний звіт ФОП підприємства: C&B будує чернетку, просить AI-аналіз, пише висновок і публікує; решта бачить лише опубліковане. AI отримує округлені
 * суми груп без ПІБ і чисел у текстах не пише: сума біля знахідки — з рядка звіту.
 */
@Component({
  selector: 'app-payroll-report',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiFormField, UiStatusBadge, UiAiBadge],
  template: `
    <section class="card" data-test="payroll-report">
      <div class="row">
        <h2 class="grow">{{ 'payroll.report.title' | transloco: { month: monthLabel(month()) } }}</h2>
        @if (list().length > 1) {
          <select class="pick" [attr.aria-label]="'payroll.report.version' | transloco" (change)="openReport($any($event.target).value)" data-test="report-pick">
            @for (r of list(); track r.id) { <option [value]="r.id" [selected]="r.id === report()?.id">{{ 'payroll.report.status.' + r.status | transloco }} · {{ r.publishedAt ?? r.builtAt | kyivDate: true }}</option> }
          </select>
        }
        @if (report(); as r) { <ui-status-badge [tone]="r.status === 'published' ? 'ok' : 'warn'" data-test="report-status">{{ 'payroll.report.status.' + r.status | transloco }}</ui-status-badge> }
        @if (canReview()) {
          <button uiButton size="sm" type="button" [disabled]="busy() || dirty()" (click)="build()" data-test="report-build">
            {{ (hasDraft() ? 'payroll.report.rebuild' : 'payroll.report.build') | transloco }}</button>
        }
      </div>

      @switch (state()) {
        @case ('loading') { <p class="mute" data-test="report-loading">{{ 'app.loading' | transloco }}</p> }
        @case ('error') { <div class="row" role="alert"><span>{{ 'payroll.report.loadError' | transloco }}</span>
          <button uiButton size="sm" type="button" (click)="load()" data-test="report-retry">{{ 'home.queue.common.retry' | transloco }}</button></div> }
        @default {
          @if (report(); as r) {
            @if (r.stale) { <p class="notice warn" data-test="report-stale">{{ (r.canEdit ? 'payroll.report.staleDraft' : 'payroll.report.stalePublished') | transloco }}</p> }
            <p class="mute small">{{ 'payroll.report.builtAt' | transloco }} {{ r.builtAt | kyivDate: true }}@if (r.publishedAt) { · {{ 'payroll.report.publishedAt' | transloco }} {{ r.publishedAt | kyivDate: true }} }
              @if (!r.figures.total.row.suppressed) { · {{ 'payroll.deviation' | transloco }} {{ signedUah(r.figures.total.row.deviation) }} ({{ signedPercent(r.figures.total.row.deviationPercent) }}) }</p>

            @if (r.canEdit) {
              <div class="row" data-test="report-ai">
                @switch (r.analysisStatus) {
                  @case ('queued') { <ui-ai-badge /><span>{{ 'payroll.report.ai.queued' | transloco }}</span>
                    <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy() || dirty()" (click)="openReport(r.id)" data-test="report-refresh">{{ 'payroll.report.ai.refresh' | transloco }}</button> }
                  @case ('failed') { <ui-ai-badge /><span>{{ 'payroll.report.ai.failed' | transloco }}</span> }
                }
                @if (r.analysisStatus !== 'queued') {
                  @if (aiOn()) {
                    <button uiButton size="sm" type="button" [disabled]="busy() || dirty() || r.figures.total.row.suppressed" (click)="analyze(r)" data-test="report-analyze">
                      {{ (r.analysisStatus === 'none' ? 'payroll.report.ai.ask' : 'payroll.report.ai.again') | transloco }}</button>
                    <span class="mute small">{{ 'payroll.report.ai.privacy' | transloco }}</span>
                  } @else { <span class="mute small" data-test="report-ai-off">{{ 'payroll.report.ai.off' | transloco }}</span> }
                }
              </div>
            }
            @if (r.analysis; as a) {
              <div class="ai" data-test="report-analysis">
                <div class="row"><ui-ai-badge /><strong>{{ 'payroll.report.ai.findings' | transloco }}</strong></div>
                <ul>
                  @for (f of a.findings; track $index) {
                    <li data-test="report-finding">
                      <div class="row"><ui-status-badge [tone]="tone[f.severity] ?? 'neutral'">{{ 'payroll.report.severity.' + f.severity | transloco }}</ui-status-badge>
                        <strong>{{ source(f).label }}</strong><span>{{ 'payroll.driver.' + f.driver | transloco }} {{ signedUah(source(f).amount) }}</span></div>
                      <div>{{ f.explanation }}</div>
                      @if (f.recommendation) { <div class="mute">{{ f.recommendation }}</div> }
                    </li>
                  }
                </ul>
                @if (a.questions.length) { <strong>{{ 'payroll.report.ai.questions' | transloco }}</strong><ul class="q">@for (q of a.questions; track $index) { <li>{{ q }}</li> }</ul> }
              </div>
            }

            @if (r.canEdit) {
              <ui-form-field #sf [label]="'payroll.report.summary' | transloco" [hint]="'payroll.report.summaryHint' | transloco">
                <textarea [id]="sf.controlId" rows="5" maxlength="4000" [value]="text()" (input)="text.set($any($event.target).value)" data-test="report-summary"></textarea>
              </ui-form-field>
              <div class="row">
                <button uiButton type="button" [disabled]="busy() || !dirty()" (click)="save(r)" data-test="report-save">{{ 'app.save' | transloco }}</button>
                @if (confirming()) {
                  <span>{{ 'payroll.report.publishConfirm' | transloco }}</span>
                  <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="publish(r)" data-test="report-publish-confirm">{{ 'payroll.report.publish' | transloco }}</button>
                  <button uiButton variant="ghost" type="button" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
                } @else {
                  <button uiButton variant="primary" type="button" [disabled]="busy() || dirty() || !r.summary.trim() || r.stale" (click)="confirming.set(true)" data-test="report-publish">{{ 'payroll.report.publish' | transloco }}</button>
                  @if (dirty()) { <span class="mute small">{{ 'payroll.report.saveFirst' | transloco }}</span> }
                }
              </div>
            } @else { <p class="summary" data-test="report-text">{{ r.summary }}</p> }
          } @else { <p class="mute" data-test="report-none">{{ (canReview() ? 'payroll.report.none' : 'payroll.report.nonePublished') | transloco }}</p> }
          @if (failed(); as f) { <p class="err" role="alert" data-test="report-error">{{ f }}</p> }
        }
      }
    </section>
  `,
  styles: `${CONTROL_STYLES}
    p { margin: 0; } .err { color: var(--ui-bad); } .summary { white-space: pre-line; max-width: 900px; }
    .pick { min-height: 30px; border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 0 8px; font: 400 13px var(--ui-sans); background: var(--ui-bg); }
    .ai { border: 1px solid var(--ui-ai-3); border-radius: var(--ui-r); padding: 10px 14px; display: flex; flex-direction: column; gap: 8px; max-width: 900px; }
    .ai ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 10px; } .ai ul.q { list-style: disc; padding-left: 18px; gap: 4px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PayrollReportPanel {
  readonly month = input.required<string>();
  readonly enterpriseId = input.required<string>();

  private readonly api = inject(CompensationService);
  private readonly auth = inject(AuthService);
  private readonly ai = inject(AiAvailability);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly tone = SEVERITY_TONE;
  protected readonly monthLabel = monthLabel;
  protected readonly signedUah = signedUah;
  protected readonly signedPercent = signedPercent;
  protected readonly state = signal<'loading' | 'ready' | 'error'>('loading');
  protected readonly list = signal<PayrollReportListItemDto[]>([]);
  protected readonly report = signal<PayrollReportDto | null>(null);
  protected readonly text = signal('');
  protected readonly busy = signal(false);
  protected readonly confirming = signal(false);
  protected readonly failed = signal('');
  protected readonly dirty = computed(() => this.report()?.canEdit === true && this.text().trim() !== this.report()?.summary);
  protected readonly hasDraft = computed(() => this.list().some((r) => r.status === 'draft'));
  protected readonly aiOn = computed(() => this.ai.isAvailable(PAYROLL_AI_TYPE));
  private seq = 0;

  constructor() {
    void this.ai.load();
    effect(() => { this.month(); this.enterpriseId(); untracked(() => this.load()); });
  }

  protected canReview(): boolean { return this.auth.hasPermission(PERMISSIONS.payrollReview); }

  /** Рядок звіту, якого стосується знахідка: назва й точна сума чинника. */
  protected source(f: PayrollFindingDto): { label: string; amount: number | null } {
    const figures = this.report()!.figures;
    const row = [figures.total, ...figures.departments, ...figures.positions].find((x) => x.ref === f.ref)?.row;
    const amount = row?.drivers.find((d) => d.code === f.driver)?.amount;
    return { label: row?.label ?? '—', amount: amount == null ? null : num(amount) };
  }

  load(prefer?: string): void {
    const at = ++this.seq;
    this.state.set('loading');
    this.reset(null);
    this.list.set([]);
    this.api.listPayrollReports({ month: this.month(), enterpriseId: this.enterpriseId() }, quiet()).subscribe({
      next: (l) => {
        if (at !== this.seq) return;
        this.list.set(l.items);
        // Чернетка — робота C&B — перша; далі остання опублікована.
        const first = l.items.find((r) => r.id === prefer) ?? l.items.find((r) => r.status === 'draft') ?? l.items[0];
        if (first) this.openReport(first.id); else this.state.set('ready');
      },
      error: () => { if (at === this.seq) this.state.set('error'); },
    });
  }

  protected openReport(id: string): void {
    const at = ++this.seq;
    this.api.getPayrollReport({ id }, quiet()).subscribe({
      next: (r) => { if (at === this.seq) { this.reset(r); this.state.set('ready'); } },
      error: () => { if (at === this.seq) { this.reset(null); this.state.set('error'); } },
    });
  }

  protected build(): void {
    this.run(this.api.buildPayrollReport({ body: { month: this.month(), enterpriseId: this.enterpriseId() } }, quiet()), 'payroll.report.built', true);
  }

  protected analyze(r: PayrollReportDto): void {
    this.run(this.api.analyzePayrollReport({ id: r.id, body: { version: r.version } }, quiet()), 'payroll.report.ai.sent');
  }

  protected save(r: PayrollReportDto): void {
    this.run(this.api.updatePayrollReportSummary({ id: r.id, body: { summary: this.text().trim(), version: r.version } }, quiet()), 'payroll.report.saved');
  }

  protected publish(r: PayrollReportDto): void {
    this.run(this.api.publishPayrollReport({ id: r.id, body: { version: r.version } }, quiet()), 'payroll.report.published', true);
  }

  private reset(r: PayrollReportDto | null): void {
    this.report.set(r);
    this.text.set(r?.summary ?? '');
    this.confirming.set(false);
    this.failed.set('');
  }

  private run(request: Observable<PayrollReportDto>, done: string, relist = false): void {
    if (this.busy()) return;
    const at = this.seq;
    this.busy.set(true);
    this.failed.set('');
    request.subscribe({
      next: (r) => {
        this.busy.set(false);
        if (at !== this.seq) return;
        this.toast.success(this.i18n.translate(done));
        if (relist) this.load(r.id); else this.reset(r);
      },
      error: (e: unknown) => {
        this.busy.set(false);
        if (at !== this.seq) return;
        this.confirming.set(false);
        this.failed.set(problemText(this.i18n, e));
        // Звіт змінили деінде: набраний висновок лишається в полі, версія — серверна, рішення за людиною.
        const current = this.report();
        const status = e instanceof HttpErrorResponse ? e.status : 0;
        if (status === 409 && current && problemCode(e) === 'comp_payroll_report_conflict')
          this.api.getPayrollReport({ id: current.id }, quiet()).subscribe({ next: (r) => { if (at === this.seq) this.report.set(r); }, error: () => undefined });
      },
    });
  }
}
