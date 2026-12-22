import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychologyService, ReportCell, ReportColumn, ReportDto, ReportSection } from 'api';
import { UiButton, UiDateInput, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { PSYCH_STYLES, fileProblem, isUnavailable, kyivToday, num, quiet, saveFile } from '../psych-common';
import { PsychUnavailable } from '../psych-unavailable';

const CODES = ['activity', 'consultations', 'diagnostics', 'interviews', 'bst', 'trainings'] as const;
const CALENDAR = ['month', 'quarter', 'year'];
const numberFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 });

/**
 * Звіти психологічної служби (БВ-12, БВ-19). Таблиці, підписи й приховування готує сервер; екран лише показує їх. `profile`: `hr` — агрегати
 * підприємств (`psych.stats.read`), `service` — кабінет психолога: головному — уся служба або власна діяльність, психологу — лише власна.
 */
@Component({
  selector: 'app-psych-reports',
  imports: [UiButton, TranslocoPipe, UiPageHeader, UiFormField, UiDateInput, UiEmptyState, KyivDatePipe, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.reports.title' | transloco" [subtitle]="'psych.reports.subtitle.' + scope() | transloco" />
    <div class="filters">
      <ui-form-field #c [label]="'psych.reports.report' | transloco">
        <select [id]="c.controlId" (change)="set(code, $any($event.target).value)" data-test="report-code">
          @for (x of codes; track x) { <option [value]="x" [selected]="code() === x">{{ 'psych.reports.codes.' + x | transloco }}</option> }
        </select>
      </ui-form-field>
      @if (lead()) {
        <ui-form-field #m [label]="'psych.reports.whose' | transloco">
          <select [id]="m.controlId" (change)="setMine($any($event.target).value === 'own')" data-test="report-whose">
            <option value="service" [selected]="!mine()">{{ 'psych.reports.service' | transloco }}</option>
            <option value="own" [selected]="mine()">{{ 'psych.reports.own' | transloco }}</option>
          </select>
        </ui-form-field>
      }
      <ui-form-field #p [label]="'psych.stats.period' | transloco">
        <select [id]="p.controlId" (change)="set(period, $any($event.target).value)" data-test="report-period">
          @for (x of periods(); track x) { <option [value]="x" [selected]="period() === x">{{ 'psych.reports.periods.' + x | transloco }}</option> }
        </select>
      </ui-form-field>
      <ui-form-field #f [label]="(period() === 'custom' ? 'psych.filter.from' : 'psych.reports.anchor') | transloco">
        <ui-date-input [inputId]="f.controlId" [value]="from()" (valueChange)="set(from, $event)" data-test="report-from" />
      </ui-form-field>
      @if (period() === 'custom') {
        <ui-form-field #t [label]="'psych.filter.to' | transloco">
          <ui-date-input [inputId]="t.controlId" [value]="to()" (valueChange)="set(to, $event)" data-test="report-to" />
        </ui-form-field>
      }
    </div>
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (off()) {
      <ui-empty-state icon="info" [title]="'psych.reports.off' | transloco" data-test="report-off" />
    } @else if (error()) {
      <p class="notice warn" role="alert" data-test="report-error">{{ error() }}</p>
    } @else if (loading()) {
      <p class="ui-mute" role="status">{{ 'psych.reports.loading' | transloco }}</p>
    }
    @if (report(); as r) {
      <div class="head">
        <h2 class="h2" data-test="report-title">{{ r.title }}: {{ r.from | kyivDate }} – {{ r.to | kyivDate }}</h2>
        <button uiButton type="button" [disabled]="saving()" (click)="save('xlsx')" data-test="export-xlsx">{{ 'psych.reports.export.xlsx' | transloco }}</button>
        <button uiButton type="button" [disabled]="saving()" (click)="save('pdf')" data-test="export-pdf">{{ 'psych.reports.export.pdf' | transloco }}</button>
      </div>
      @if (saveError()) { <p class="notice warn" role="alert" data-test="export-error">{{ saveError() }}</p> }
      @if (r.profile !== 'own') { <p class="notice" data-test="report-note">{{ 'psych.reports.note' | transloco: { min: n(r.minGroup) } }}</p> }
      <div class="stack">
        @for (s of r.sections; track s.key) {
          <section class="card" [attr.data-test]="'section-' + s.key">
            @if (s.rows.length === 0) {
              <h3 class="h3">{{ s.title }}</h3>
              <p class="ui-mute">{{ 'psych.reports.empty' | transloco }}</p>
            } @else {
              <table>
                <caption>{{ s.title }}</caption>
                <thead><tr>
                  @if (grouped(s)) { <th scope="col">{{ 'psych.reports.enterprise' | transloco }}</th> }
                  <th scope="col">{{ s.rowTitle }}</th>
                  @for (c of s.columns; track c.key) { <th scope="col" class="num">{{ c.title }}</th> }
                </tr></thead>
                <tbody>
                  @for (row of s.rows; track row.key) {
                    <tr [attr.data-row]="row.key">
                      @if (grouped(s)) { <td>{{ row.group }}</td> }
                      <th scope="row">{{ row.label }}</th>
                      @for (c of s.columns; track c.key) { <td class="num">{{ cell(row.cells[$index], c, r) }}</td> }
                    </tr>
                  }
                </tbody>
              </table>
            }
            @if (s.note) { <p class="ui-mute small">{{ s.note }}</p> }
          </section>
        }
      </div>
    }
  `,
  styles: PSYCH_STYLES + `
    .head { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; margin: 4px 0 12px; }
    .h2 { flex: 1 1 auto; font-size: 15px; font-weight: 600; margin: 0; }
    .notice { margin: 0 0 12px; }
    .card { overflow-x: auto; }
    table { width: 100%; border-collapse: collapse; }
    caption, .card .h3 { text-align: left; font-size: 14px; font-weight: 600; color: var(--ui-ink); padding-bottom: 8px; }
    th, td { text-align: left; padding: 8px 12px 8px 0; border-bottom: 1px solid var(--ui-line); font-weight: 400; }
    thead th { font-size: 12px; font-weight: 600; color: var(--ui-mute); vertical-align: bottom; }
    tbody tr:last-child > * { border-bottom: 0; }
    .num { text-align: right; font-variant-numeric: tabular-nums; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychReports implements OnInit {
  /** З даних маршруту: `hr` або `service`. */
  readonly profile = input<'hr' | 'service'>('service');
  private readonly api = inject(PsychologyService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly isLead = inject(AuthService).hasPermission(PERMISSIONS.psychStaffManage);

  protected readonly codes = CODES;
  protected readonly code = signal<string>('activity');
  protected readonly period = signal<string>('month');
  protected readonly from = signal<string>(kyivToday());
  protected readonly to = signal<string>(kyivToday());
  protected readonly mine = signal(false);
  protected readonly lead = computed(() => this.profile() === 'service' && this.isLead);
  protected readonly scope = computed(() => (this.profile() === 'hr' ? 'hr' : this.lead() && !this.mine() ? 'service' : 'own'));
  /** Тиждень і довільний період — лише для власної діяльності: під порогом вони дозволили б відняти період від періоду. */
  protected readonly periods = computed(() => (this.scope() === 'own' ? ['week', ...CALENDAR, 'custom'] : CALENDAR));

  protected readonly report = signal<ReportDto | null>(null);
  protected readonly loading = signal(false);
  protected readonly off = signal(false);
  protected readonly unavailable = signal(false);
  protected readonly error = signal('');
  protected readonly saving = signal(false);
  protected readonly saveError = signal('');
  protected readonly n = num;
  private request = 0;

  ngOnInit(): void { this.load(); }

  protected set(field: { set(v: string): void }, value: string): void { field.set(value); this.load(); }

  protected setMine(mine: boolean): void {
    this.mine.set(mine);
    if (!this.periods().includes(this.period())) this.period.set('month');
    this.load();
  }

  protected grouped(s: ReportSection): boolean { return s.rows.some((r) => r.group); }

  protected cell(c: ReportCell, column: ReportColumn, r: ReportDto): string {
    if (c.suppressed || c.value == null) return r.profile === 'own' && column.kind !== 'score' ? '—' : `< ${num(r.minGroup)}`;
    return column.kind === 'percent' ? `${Math.round(num(c.value) * 100)}%` : numberFmt.format(num(c.value));
  }

  /** Файл із тими самими фільтрами, що й показаний звіт: зміна фільтра прибирає звіт разом з кнопками. */
  protected save(format: 'xlsx' | 'pdf'): void {
    const r = this.report();
    if (!r || this.saving()) return;
    const { code, ...filters } = this.filters();
    this.saving.set(true);
    this.saveError.set('');
    const params = { code, body: { format, filters } };
    const call = this.profile() === 'hr' ? this.api.exportPsychHrReport(params, quiet()) : this.api.exportPsychServiceReport(params, quiet());
    // Після виходу зі сторінки конфіденційний файл не зберігається.
    call.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (file) => { this.saving.set(false); saveFile(file, `psych-${code}-${r.from}-${r.to}.${format}`); },
      error: async (e: HttpErrorResponse) => {
        const title = await fileProblem(e);
        this.saving.set(false);
        // За час запиту могли відкрити інший звіт: помилка стосується попереднього.
        if (this.report() === r) this.saveError.set(title ?? this.i18n.translate('psych.reports.export.failed'));
      },
    });
  }

  private filters(): { code: string; period: string; from: string; to: string | null; mine: boolean } {
    const period = this.period();
    return { code: this.code(), period, from: this.from(), to: period === 'custom' ? this.to() : null, mine: !this.lead() || this.mine() };
  }

  private load(): void {
    const { code, period, from, to, mine } = this.filters();
    // Попередній звіт прибираємо одразу: під новими фільтрами його числа читалися б як відповідь на них.
    this.report.set(null);
    this.saveError.set('');
    const id = ++this.request;
    // Порожня чи недописана дата — чекаємо, поки її введуть.
    if (!from || (period === 'custom' && !to)) return;
    this.loading.set(true);
    const call = this.profile() === 'hr'
      ? this.api.getPsychHrReport({ code, period, from }, quiet())
      : this.api.getPsychServiceReport({ code, period, from, ...(to ? { to } : {}), mine }, quiet());
    call.subscribe({
      next: (r) => { if (id === this.request) this.show(r, null); },
      error: (e: HttpErrorResponse) => { if (id === this.request) this.show(null, e); },
    });
  }

  private show(r: ReportDto | null, e: HttpErrorResponse | null): void {
    this.loading.set(false);
    this.report.set(r);
    this.unavailable.set(!!e && isUnavailable(e));
    this.off.set(e?.status === 404);
    this.error.set(e && e.status !== 404 && !isUnavailable(e) ? ((e.error as { title?: string } | null)?.title ?? e.message) : '');
  }
}
