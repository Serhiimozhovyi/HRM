import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CompensationService, SalaryRangeImportReportDto, SalaryRangeImportRunDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { num, quiet } from '../hr-control/control-common';
import { problemCode } from '../payroll/payroll-common';
import { isOff, rangeError } from './compensation-common';

const MAX_BYTES = 20 * 1024 * 1024;

/**
 * Завантаження вилок (`comp.import`): «Перевірити» нічого не змінює, «Застосувати» повністю замінює наявні вилки. На відміну від ФОП, рядки
 * з помилками пропускаються, а решта записується, тож про це попереджаємо до застосування.
 */
@Component({
  selector: 'app-salary-range-import',
  imports: [TranslocoPipe, KyivDatePipe, UiFormField, UiButton, UiStatusBadge, UiEmptyState],
  template: `
    @if (off()) { <ui-empty-state icon="info" [title]="'salaryRanges.off' | transloco" data-test="import-off" /> } @else {
    <form class="form" (submit)="$event.preventDefault(); check()">
      <ui-form-field #f [label]="'salaryRanges.import.file' | transloco" [error]="fileError()">
        <input [id]="f.controlId" type="file" accept=".xlsx,.json" [disabled]="busy()" (change)="pick($event)" data-test="ranges-file" />
      </ui-form-field>
      <p class="mute">{{ 'salaryRanges.import.hint' | transloco }}
        <button type="button" class="link" (click)="template()" data-test="ranges-template">{{ 'salaryRanges.import.template' | transloco }}</button></p>
      @if (failed(); as e) { <p class="err" role="alert" data-test="ranges-import-error">{{ e }}</p> }
      @if (lost(); as l) {
        <section class="confirm" role="alert" data-test="ranges-confirm">
          <p>{{ 'salaryRanges.import.confirmText' | transloco: l }}</p>
          <label class="row"><input type="checkbox" [checked]="confirmed()" (change)="confirmed.set($any($event.target).checked)" data-test="ranges-confirm-check" /> {{ 'salaryRanges.import.confirmCheck' | transloco }}</label>
        </section>
      }
      <div class="row">
        <button uiButton type="submit" [disabled]="busy()" data-test="ranges-check">{{ (busy() ? 'salaryRanges.import.busy' : 'salaryRanges.import.check') | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy() || !ready() || (lost() !== null && !confirmed())" (click)="apply()" data-test="ranges-apply">
          {{ (skipping() ? 'salaryRanges.import.applyPartly' : 'salaryRanges.import.apply') | transloco }}</button>
      </div>
    </form>

    @if (report(); as r) {
      <section class="block" aria-live="polite" data-test="ranges-report">
        <h2>{{ (r.dryRun ? (num(r.inserted) ? 'salaryRanges.import.checked' : 'salaryRanges.import.nothing') : 'salaryRanges.import.applied') | transloco }}</h2>
        <div class="row">
          <ui-status-badge tone="accent">{{ (r.dryRun ? 'salaryRanges.import.willLoad' : 'salaryRanges.import.loaded') | transloco }}: {{ num(r.inserted) }}</ui-status-badge>
          <ui-status-badge tone="neutral">{{ (r.dryRun ? 'salaryRanges.import.willReplace' : 'salaryRanges.import.replaced') | transloco }}: {{ num(r.replaced) }}</ui-status-badge>
          <ui-status-badge [tone]="num(r.lost) ? 'warn' : 'neutral'">{{ 'salaryRanges.import.lost' | transloco }}: {{ num(r.lost) }}</ui-status-badge>
          <ui-status-badge [tone]="num(r.rejected) ? 'bad' : 'ok'">{{ 'salaryRanges.import.rejected' | transloco }}: {{ num(r.rejected) }}</ui-status-badge>
        </div>
        @if (skipping()) { <p data-test="ranges-skip-note">{{ 'salaryRanges.import.skipNote' | transloco }}</p> }
        @if (r.errors.length) {
          <table>
            <caption class="ui-sr-only">{{ 'salaryRanges.import.errors' | transloco }}</caption>
            <thead><tr><th scope="col">{{ 'salaryRanges.import.row' | transloco }}</th><th scope="col">{{ 'salaryRanges.import.extRef' | transloco }}</th><th scope="col">{{ 'salaryRanges.import.error' | transloco }}</th></tr></thead>
            <tbody>@for (e of r.errors; track $index) { <tr data-test="ranges-row-error"><td>{{ e.row }}</td><td>{{ e.extRef || '—' }}</td><td>{{ errorLabel(e.code) }}</td></tr> }</tbody>
          </table>
        }
      </section>
    }

    <section class="block" data-test="ranges-history">
      <h2>{{ 'salaryRanges.import.history' | transloco }}</h2>
      @if (historyError(); as e) { <p class="err" role="alert">{{ e }} <button type="button" class="link" (click)="loadHistory(true)">{{ 'salaryRanges.retry' | transloco }}</button></p> }
      @else if (historyLoaded() && !history().length) { <p class="mute">{{ 'salaryRanges.import.noHistory' | transloco }}</p> }
      @if (history().length) {
        <table>
          <caption class="ui-sr-only">{{ 'salaryRanges.import.history' | transloco }}</caption>
          <thead><tr>@for (c of ['at', 'result', 'loaded', 'replaced', 'rejected']; track c) { <th scope="col">{{ 'salaryRanges.import.' + c | transloco }}</th> }</tr></thead>
          <tbody>
            @for (h of history(); track h.id) {
              <tr data-test="ranges-history-row">
                <td>{{ h.startedAt | kyivDate: true }}@if (h.adapter === 'stub') { <span class="mute"> {{ 'salaryRanges.import.testData' | transloco }}</span> }</td>
                <td>{{ (h.dryRun ? 'salaryRanges.import.resultDry' : h.finishedAt ? 'salaryRanges.import.resultApplied' : 'salaryRanges.import.resultOpen') | transloco }}</td>
                <!-- У перевірці сервер кількостей не зберігає: нуль тут збрехав би. -->
                <td>{{ h.dryRun ? '—' : num(h.inserted) }}</td><td>{{ h.dryRun ? '—' : num(h.replaced) }}</td>
                <td>{{ num(h.rejected) }}
                  @if (h.errors.length) { <button type="button" class="link" [attr.aria-expanded]="open() === h.id" (click)="open.set(open() === h.id ? '' : h.id)" data-test="ranges-history-errors">{{ (open() === h.id ? 'salaryRanges.import.hideErrors' : 'salaryRanges.import.showErrors') | transloco }}</button> }
                </td>
              </tr>
              @if (open() === h.id) {
                <tr><td colspan="5"><ul data-test="ranges-history-list">@for (e of h.errors; track $index) { <li>{{ 'salaryRanges.import.rowLine' | transloco: { row: e.row } }}{{ e.extRef ? ', ' + e.extRef : '' }}: {{ errorLabel(e.code) }}</li> }</ul></td></tr>
              }
            }
          </tbody>
        </table>
        @if (cursor()) { <div><button uiButton size="sm" type="button" (click)="loadHistory(false)">{{ 'salaryRanges.more' | transloco }}</button></div> }
      }
    </section>
    }
  `,
  styles: `
    .form { display: flex; flex-direction: column; gap: 12px; max-width: 640px; font-size: 13px; } p { margin: 0; } .err { color: var(--ui-bad); } .mute { color: var(--ui-mute); }
    .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    .link { border: 0; background: none; padding: 0; font: inherit; color: var(--ui-acc); cursor: pointer; text-decoration: underline; }
    .block { margin-top: 24px; max-width: 900px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; } h2 { font-size: 14px; margin: 0; }
    .confirm { border: 1px solid var(--ui-warn); background: var(--ui-warn-2); border-radius: var(--ui-r); padding: 10px 14px; display: flex; flex-direction: column; gap: 8px; }
    table { width: 100%; border-collapse: collapse; } th { text-align: left; font-weight: 500; color: var(--ui-mute); font-size: 12px; } th, td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); } ul { margin: 0; padding-left: 18px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SalaryRangeImport implements OnInit {
  private readonly api = inject(CompensationService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly num = num;
  protected readonly file = signal<File | null>(null);
  protected readonly fileError = signal('');
  protected readonly busy = signal(false);
  protected readonly off = signal(false);
  protected readonly failed = signal('');
  protected readonly report = signal<SalaryRangeImportReportDto | null>(null);
  protected readonly lost = signal<{ lost: number; existing: number } | null>(null);
  protected readonly confirmed = signal(false);
  protected readonly history = signal<SalaryRangeImportRunDto[]>([]);
  protected readonly historyLoaded = signal(false);
  protected readonly historyError = signal('');
  protected readonly cursor = signal<string | null>(null);
  protected readonly open = signal('');
  /** Перевірений файл, у якому є що записати. */
  protected readonly ready = computed(() => !!this.report()?.dryRun && num(this.report()?.inserted) > 0);
  protected readonly skipping = computed(() => this.ready() && num(this.report()?.rejected) > 0);

  ngOnInit(): void { this.loadHistory(true); }

  protected errorLabel(code: string): string {
    const key = `salaryRanges.import.codes.${code}`;
    const text = this.i18n.translate(key);
    return text === key ? this.i18n.translate('salaryRanges.import.codes.other') : text;
  }

  protected pick(event: Event): void {
    this.file.set((event.target as HTMLInputElement).files?.item(0) ?? null);
    this.reset();
  }

  protected check(): void {
    if (this.busy()) return;
    const file = this.file();
    if (!file) { this.fileError.set(this.i18n.translate('salaryRanges.import.chooseFile')); return; }
    if (file.size > MAX_BYTES) { this.fileError.set(this.i18n.translate('salaryRanges.import.tooBig')); return; }
    this.reset();
    this.send(file, { dryRun: true });
  }

  protected apply(): void {
    const file = this.file();
    if (!file || !this.ready() || this.busy()) return;
    this.failed.set('');
    this.send(file, this.lost() && this.confirmed() ? { confirmDeletes: true } : {});
  }

  private send(file: File, options: { dryRun?: true; confirmDeletes?: true }): void {
    this.busy.set(true);
    this.api.importSalaryRanges({ body: { file }, ...options }, quiet()).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.reset();
        this.report.set(r);
        if (!r.dryRun) { this.toast.success(this.i18n.translate('salaryRanges.import.done')); }
        this.loadHistory(true);
      },
      error: (e: unknown) => {
        this.busy.set(false);
        if (problemCode(e) === 'confirmation_required') {
          const p = (e as HttpErrorResponse).error as { lost?: number; existing?: number };
          this.lost.set({ lost: num(p.lost), existing: num(p.existing) });
          this.confirmed.set(false);
        } else if (isOff(e)) this.off.set(true);
        else this.failed.set(rangeError(this.i18n, e));
      },
    });
  }

  protected template(): void {
    this.api.getSalaryRangeImportTemplate({}, quiet()).subscribe({
      next: (body) => {
        const url = URL.createObjectURL(body as unknown as Blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'salary-ranges-template.xlsx';
        a.click();
        URL.revokeObjectURL(url);
      },
      // Тіло помилки прийшло б файлом, тож показуємо загальний текст.
      error: () => this.failed.set(this.i18n.translate('errors.generic')),
    });
  }

  protected loadHistory(reset: boolean): void {
    const cursor = reset ? null : this.cursor();
    this.historyError.set('');
    this.api.listSalaryRangeImports(cursor ? { cursor } : {}, quiet()).subscribe({
      next: (p) => { this.historyLoaded.set(true); this.history.update((l) => (reset ? p.items : [...l, ...p.items])); this.cursor.set(p.nextCursor); },
      error: (e: unknown) => { if (isOff(e)) this.off.set(true); else this.historyError.set(rangeError(this.i18n, e)); },
    });
  }

  private reset(): void { this.fileError.set(''); this.failed.set(''); this.report.set(null); this.lost.set(null); this.confirmed.set(false); }
}
