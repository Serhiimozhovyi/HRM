import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CompensationService, PayrollImportReportDto, PayrollImportRunDto } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { CONTROL_STYLES, num, quiet } from '../hr-control/control-common';
import { monthLabel, problemCode, problemText } from './payroll-common';

/**
 * Завантаження бюджету ФОП і зведених нарахувань (`comp.payroll.import`): «Перевірити» — пробний запуск, «Застосувати» — запис. Файл з помилками рядків
 * не застосовується зовсім. Якщо зникає багато наявних рядків, сервер відповідає 409 і просить підтвердження.
 */
@Component({
  selector: 'app-payroll-import',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiFormField, UiButton, UiStatusBadge],
  template: `
    <ui-page-header [title]="'payroll.import.title' | transloco" [subtitle]="'payroll.import.subtitle' | transloco">
      <a uiButton variant="ghost" routerLink="/payroll">{{ 'payroll.import.back' | transloco }}</a>
    </ui-page-header>

    <form class="form" (submit)="$event.preventDefault(); check()">
      <ui-form-field #f [label]="'payroll.import.file' | transloco" [error]="fileError()">
        <input [id]="f.controlId" type="file" accept=".xlsx,.json" (change)="pick($event)" data-test="payroll-file" />
      </ui-form-field>
      <p class="mute">{{ 'payroll.import.hint' | transloco }}
        <button type="button" class="link" (click)="template()" data-test="payroll-template">{{ 'payroll.import.template' | transloco }}</button></p>
      <div class="row">
        <button uiButton type="submit" [disabled]="busy()" data-test="payroll-check">{{ (busy() ? 'payroll.import.busy' : 'payroll.import.check') | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy() || !ready() || (lost() !== null && !confirmed())" (click)="apply()" data-test="payroll-apply">
          {{ 'payroll.import.apply' | transloco }}</button>
      </div>
      @if (failed(); as e) { <p class="err" role="alert" data-test="payroll-import-error">{{ e }}</p> }
    </form>

    @if (lost(); as l) {
      <section class="confirm" role="alert" data-test="payroll-confirm">
        <p>{{ 'payroll.import.confirmText' | transloco: l }}</p>
        <label class="row"><input type="checkbox" [checked]="confirmed()" (change)="confirmed.set($any($event.target).checked)" data-test="payroll-confirm-check" />
          {{ 'payroll.import.confirmCheck' | transloco }}</label>
      </section>
    }

    @if (report(); as r) {
      <section class="block" aria-live="polite" data-test="payroll-import-report">
        <h2>{{ (r.applied ? 'payroll.import.applied' : num(r.rejected) ? 'payroll.import.rejectedTitle' : 'payroll.import.checked') | transloco }}</h2>
        <div class="row">
          <ui-status-badge tone="neutral">{{ 'payroll.import.months' | transloco }}: {{ months(r.months) }}</ui-status-badge>
          <ui-status-badge tone="accent">{{ 'payroll.import.budgetRows' | transloco }}: {{ num(r.budgetRows) }}</ui-status-badge>
          <ui-status-badge tone="accent">{{ 'payroll.import.accrualRows' | transloco }}: {{ num(r.accrualRows) }}</ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'payroll.import.existing' | transloco: { existing: num(r.existing), lost: num(r.lost) } }}</ui-status-badge>
          <ui-status-badge [tone]="num(r.rejected) ? 'bad' : 'ok'">{{ 'payroll.import.rejected' | transloco }}: {{ num(r.rejected) }}</ui-status-badge>
        </div>
        @if (r.errors.length) {
          <p>{{ 'payroll.import.fixAll' | transloco }}</p>
          <table>
            <caption class="ui-sr-only">{{ 'payroll.import.errors' | transloco }}</caption>
            <thead><tr><th scope="col">{{ 'payroll.import.sheet' | transloco }}</th><th scope="col">{{ 'payroll.import.row' | transloco }}</th>
              <th scope="col">{{ 'payroll.import.extRef' | transloco }}</th><th scope="col">{{ 'payroll.import.error' | transloco }}</th></tr></thead>
            <tbody>
              @for (e of r.errors; track $index) { <tr data-test="payroll-import-row-error"><td>{{ e.sheet }}</td><td>{{ e.row }}</td><td class="ui-mono">{{ e.extRef }}</td><td>{{ errorLabel(e.code) }}</td></tr> }
            </tbody>
          </table>
        }
      </section>
    }

    <section class="block" data-test="payroll-history">
      <h2>{{ 'payroll.import.history' | transloco }}</h2>
      @if (history().length === 0) { <p class="mute">{{ 'payroll.import.noHistory' | transloco }}</p> } @else {
        <table>
          <thead><tr>
            <th scope="col">{{ 'payroll.import.at' | transloco }}</th><th scope="col">{{ 'payroll.import.result' | transloco }}</th><th scope="col">{{ 'payroll.import.months' | transloco }}</th>
            <th scope="col">{{ 'payroll.import.budgetRows' | transloco }}</th><th scope="col">{{ 'payroll.import.accrualRows' | transloco }}</th><th scope="col">{{ 'payroll.import.rejected' | transloco }}</th>
          </tr></thead>
          <tbody>
            @for (h of history(); track h.id) {
              <tr data-test="payroll-history-row">
                <td>{{ h.startedAt | kyivDate: true }}@if (h.adapter === 'stub') { <span class="chip"> {{ 'payroll.testData' | transloco }}</span> }</td>
                <td>{{ (h.applied ? 'payroll.import.resultApplied' : h.dryRun ? 'payroll.import.resultDry' : 'payroll.import.resultRejected') | transloco }}</td>
                <td>{{ months(h.months) }}</td><td>{{ num(h.budgetRows) }}</td><td>{{ num(h.accrualRows) }}</td><td>{{ num(h.rejected) }}</td>
              </tr>
            }
          </tbody>
        </table>
      }
    </section>
  `,
  styles: `${CONTROL_STYLES}
    .form { display: flex; flex-direction: column; gap: 12px; max-width: 640px; } p { margin: 0; } .err { color: var(--ui-bad); }
    .link { border: 0; background: none; padding: 0; font: inherit; color: var(--ui-acc); cursor: pointer; text-decoration: underline; }
    .block { margin-top: 24px; max-width: 900px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; } .block h2 { font-size: 14px; margin: 0; }
    .confirm { margin-top: 16px; max-width: 640px; border: 1px solid var(--ui-warn); background: var(--ui-warn-2); border-radius: var(--ui-r); padding: 10px 14px; font-size: 13px; display: flex; flex-direction: column; gap: 8px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; } th { text-align: left; font-weight: 500; color: var(--ui-mute); font-size: 12px; }
    th, td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PayrollImport implements OnInit {
  private readonly api = inject(CompensationService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly num = num;
  protected readonly file = signal<File | null>(null);
  protected readonly fileError = signal('');
  protected readonly busy = signal(false);
  protected readonly failed = signal('');
  protected readonly report = signal<PayrollImportReportDto | null>(null);
  /** Пробний запуск без помилок: файл можна застосувати. */
  protected readonly ready = signal(false);
  protected readonly lost = signal<{ lost: number; existing: number } | null>(null);
  protected readonly confirmed = signal(false);
  protected readonly history = signal<PayrollImportRunDto[]>([]);

  ngOnInit(): void { this.loadHistory(); }

  protected months(list: readonly string[]): string { return list.length ? list.map(monthLabel).join(', ') : '—'; }

  protected errorLabel(code: string): string {
    const key = `payroll.import.codes.${code}`;
    const text = this.i18n.translate(key);
    return text === key ? code : text;
  }

  protected pick(event: Event): void {
    this.file.set((event.target as HTMLInputElement).files?.item(0) ?? null);
    this.reset();
  }

  protected check(): void {
    const file = this.file();
    if (!file) { this.fileError.set(this.i18n.translate('payroll.import.chooseFile')); return; }
    this.reset();
    this.busy.set(true);
    this.api.importPayroll({ body: { file }, dryRun: true }, quiet()).subscribe({
      next: (r) => { this.busy.set(false); this.report.set(r); this.ready.set(num(r.rejected) === 0); this.loadHistory(); },
      error: (e: unknown) => this.fail(e),
    });
  }

  protected apply(): void {
    const file = this.file();
    if (!file || !this.ready() || this.busy()) return;
    this.busy.set(true);
    this.failed.set('');
    this.api.importPayroll({ body: { file }, ...(this.lost() && this.confirmed() ? { confirmDeletes: true } : {}) }, quiet()).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.reset();
        this.report.set(r);
        if (r.applied) this.toast.success(this.i18n.translate('payroll.import.done'));
        this.loadHistory();
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  protected template(): void {
    this.api.getPayrollImportTemplate({}, quiet()).subscribe({
      next: (body) => {
        const url = URL.createObjectURL(body as unknown as Blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'payroll-template.xlsx';
        a.click();
        URL.revokeObjectURL(url);
      },
      error: () => this.failed.set(this.i18n.translate('errors.generic')),
    });
  }

  private reset(): void {
    this.fileError.set(''); this.failed.set(''); this.report.set(null); this.ready.set(false); this.lost.set(null); this.confirmed.set(false);
  }

  private fail(e: unknown): void {
    this.busy.set(false);
    if (problemCode(e) === 'confirmation_required') {
      const p = (e as HttpErrorResponse).error as { lost?: number; existing?: number };
      this.lost.set({ lost: num(p.lost), existing: num(p.existing) });
      this.confirmed.set(false);
      return;
    }
    this.failed.set(problemText(this.i18n, e));
  }

  private loadHistory(): void {
    this.api.listPayrollImports({}, quiet()).subscribe({ next: (p) => this.history.set(p.items), error: () => this.history.set([]) });
  }
}
