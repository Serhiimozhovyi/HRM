import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MilitaryImportItemDto, MilitaryImportReport, MilitaryService } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { CONTROL_STYLES, num, quiet } from '../hr-control/control-common';

/**
 * «Імпорт військового обліку» (`/military/import`, дозвіл `hradmin.military.import`): файл `.xlsx` або `.json` (повний знімок джерела) у два
 * кроки. «Перевірити» робить пробний запуск (`dryRun`, нічого не зберігається), «Застосувати» зберігає. Якщо файл зніме з джерела багато записів,
 * сервер вимагає підтвердження (звіт `confirmationRequired`, або 409 з тим самим звітом); без нього змін немає. Звіт має лише коди, без значень.
 */
@Component({
  selector: 'app-military-import',
  imports: [NgTemplateOutlet, RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiFormField, UiButton, UiStatusBadge],
  template: `
    <ui-page-header [title]="'military.import.title' | transloco" [subtitle]="'military.import.subtitle' | transloco">
      <a uiButton variant="ghost" routerLink="/military">{{ 'military.record.back' | transloco }}</a>
    </ui-page-header>

    <form class="form" (submit)="$event.preventDefault(); check()">
      <ui-form-field #f [label]="'military.import.file' | transloco" [error]="fileError()">
        <input [id]="f.controlId" type="file" accept=".xlsx,.json,application/json,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
               (change)="pick($event)" data-test="military-file" />
      </ui-form-field>
      <p class="mute">{{ 'military.import.hint' | transloco }} <a href="samples/military.xlsx" download data-test="military-sample">{{ 'military.import.sample' | transloco }}</a></p>
      <div class="row">
        <button uiButton variant="secondary" type="submit" [disabled]="busy()" data-test="military-check">{{ (busy() ? 'military.import.busy' : 'military.import.check') | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy() || !checked() || (needsConfirm() && !confirmed())" (click)="apply()" data-test="military-apply">
          {{ 'military.import.apply' | transloco }}
        </button>
      </div>
    </form>

    @if (needsConfirm()) {
      <section class="confirm" role="alert" data-test="military-confirm">
        <h2>{{ 'military.import.confirmTitle' | transloco }}</h2>
        <p data-test="military-confirm-text">{{ 'military.import.confirmText' | transloco: { n: removed() } }}</p>
        <label class="check"><input type="checkbox" [checked]="confirmed()" (change)="confirmed.set($any($event.target).checked)" data-test="military-confirm-check" />
          {{ 'military.import.confirmCheck' | transloco }}</label>
      </section>
    }

    @if (checked(); as r) {
      <p class="mute" data-test="military-dry-note">{{ 'military.import.dryNote' | transloco }}</p>
      <ng-container *ngTemplateOutlet="reportTpl; context: { $implicit: r, test: 'military-check-report' }" />
    }
    @if (report(); as r) {
      <ng-container *ngTemplateOutlet="reportTpl; context: { $implicit: r, test: 'military-report' }" />
    }

    <ng-template #reportTpl let-r let-test="test">
      <section class="report" aria-live="polite" [attr.data-test]="test">
        <h2>{{ 'military.import.report' | transloco }}</h2>
        <div class="counts">
          <ui-status-badge tone="ok">{{ 'military.import.created' | transloco }}: <span data-test="cnt-created">{{ num(r.created) }}</span></ui-status-badge>
          <ui-status-badge tone="accent">{{ 'military.import.updated' | transloco }}: <span data-test="cnt-updated">{{ num(r.updated) }}</span></ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'military.import.detailsChanged' | transloco }}: <span data-test="cnt-details">{{ num(r.detailsChanged) }}</span></ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'military.import.removed' | transloco }}: <span data-test="cnt-removed">{{ num(r.removed) }}</span></ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'military.import.restored' | transloco }}: <span data-test="cnt-restored">{{ num(r.restored) }}</span></ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'military.import.unchanged' | transloco }}: <span data-test="cnt-unchanged">{{ num(r.unchanged) }}</span></ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'military.import.tasks' | transloco }}: <span data-test="cnt-tasks">{{ num(r.tasksOpened) }}</span></ui-status-badge>
          <ui-status-badge [tone]="r.errors.length ? 'bad' : 'neutral'">{{ 'military.import.rejected' | transloco }}: <span data-test="cnt-rejected">{{ num(r.rejected) }}</span></ui-status-badge>
        </div>
        @if (r.errors.length) {
          <table data-test="military-errors">
            <caption class="ui-sr-only">{{ 'military.import.errors' | transloco }}</caption>
            <thead><tr>
              <th scope="col">{{ 'military.import.row' | transloco }}</th><th scope="col">{{ 'military.import.extRef' | transloco }}</th><th scope="col">{{ 'military.import.code' | transloco }}</th>
            </tr></thead>
            <tbody>
              @for (e of r.errors; track $index) {
                <tr data-test="military-error"><td class="ui-mono">{{ e.row }}</td><td class="ui-mono">{{ e.extRef }}</td><td>{{ errorLabel(e.code) }}</td></tr>
              }
            </tbody>
          </table>
        } @else {
          <p class="mute">{{ 'military.import.noErrors' | transloco }}</p>
        }
      </section>
    </ng-template>

    <section class="report" data-test="military-history">
      <h2>{{ 'military.import.history' | transloco }}</h2>
      @if (history().length === 0) { <p class="mute">{{ 'military.import.noHistory' | transloco }}</p> } @else {
        <table>
          <thead><tr>
            <th scope="col">{{ 'military.import.columns.at' | transloco }}</th><th scope="col">{{ 'military.import.columns.by' | transloco }}</th>
            <th scope="col">{{ 'military.import.columns.adapter' | transloco }}</th><th scope="col">{{ 'military.import.columns.source' | transloco }}</th>
            <th scope="col">{{ 'military.import.columns.created' | transloco }}</th><th scope="col">{{ 'military.import.columns.updated' | transloco }}</th>
            <th scope="col">{{ 'military.import.columns.removed' | transloco }}</th><th scope="col">{{ 'military.import.columns.rejected' | transloco }}</th>
          </tr></thead>
          <tbody>
            @for (h of history(); track h.id) {
              <tr data-test="history-row">
                <td class="ui-mono">{{ h.startedAt | kyivDate: true }}@if (h.dryRun) { <span class="chip"> {{ 'military.import.dry' | transloco }}</span> }</td>
                <td>{{ h.byName ?? '—' }}</td><td>{{ h.adapter }}</td><td class="ui-mono">{{ h.source }}</td>
                <td>{{ num(h.created) }}</td><td>{{ num(h.updated) }}</td><td>{{ num(h.removed) }}</td><td>{{ num(h.rejected) }}</td>
              </tr>
            }
          </tbody>
        </table>
      }
    </section>
  `,
  styles: `${CONTROL_STYLES}
    .form { display: flex; flex-direction: column; gap: 12px; max-width: 560px; }
    .report { margin-top: 24px; max-width: 900px; }
    .report h2, .confirm h2 { font-size: 14px; margin: 0 0 10px; }
    .counts { display: flex; gap: 8px; flex-wrap: wrap; margin-bottom: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th { text-align: left; font-weight: 500; color: var(--ui-mute); font-size: 12px; padding: 8px 10px; border-bottom: 1px solid var(--ui-line); }
    td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); }
    .confirm { margin-top: 16px; max-width: 560px; border: 1px solid var(--ui-warn); background: var(--ui-warn-2); border-radius: var(--ui-r); padding: 10px 14px; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MilitaryImport implements OnInit {
  private readonly api = inject(MilitaryService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly num = num;
  protected readonly file = signal<File | null>(null);
  protected readonly busy = signal(false);
  protected readonly checked = signal<MilitaryImportReport | null>(null);
  protected readonly report = signal<MilitaryImportReport | null>(null);
  protected readonly needsConfirm = signal(false);
  protected readonly confirmed = signal(false);
  protected readonly removed = signal(0);
  protected readonly fileError = signal('');
  protected readonly history = signal<MilitaryImportItemDto[]>([]);

  ngOnInit(): void { this.loadHistory(); }

  private loadHistory(): void {
    this.api.listMilitaryImports({}, quiet()).subscribe({ next: (p) => this.history.set(p.items), error: () => this.history.set([]) });
  }

  protected pick(event: Event): void {
    this.file.set((event.target as HTMLInputElement).files?.item(0) ?? null);
    this.fileError.set('');
    this.reset();
  }

  private reset(): void {
    this.checked.set(null);
    this.report.set(null);
    this.needsConfirm.set(false);
    this.confirmed.set(false);
  }

  protected errorLabel(code: string): string {
    const key = `military.errorCode.${code}`;
    const text = this.i18n.translate(key);
    return text === key ? code : text;
  }

  protected check(): void {
    const file = this.requireFile();
    if (!file) return;
    this.busy.set(true);
    this.reset();
    this.api.importMilitary({ body: { file }, dryRun: true }, quiet()).subscribe({
      next: (r) => {
        this.checked.set(r);
        this.requireConfirm(r);
        this.busy.set(false);
      },
      error: (e) => this.fail(e),
    });
  }

  protected apply(): void {
    const file = this.requireFile();
    if (!file || !this.checked()) return;
    const needs = this.needsConfirm();
    if (needs && !this.confirmed()) return;
    this.busy.set(true);
    this.api.importMilitary({ body: { file }, ...(needs ? { confirmDeletes: true } : {}) }, quiet()).subscribe({
      next: (r) => {
        this.report.set(r);
        this.checked.set(null);
        this.needsConfirm.set(false);
        this.confirmed.set(false);
        this.busy.set(false);
        this.toast.success(this.i18n.translate('military.import.done'));
        this.loadHistory();
      },
      error: (e) => this.fail(e),
    });
  }

  private requireConfirm(r: MilitaryImportReport): void {
    this.needsConfirm.set(r.confirmationRequired === true);
    this.removed.set(num(r.removed));
  }

  /** 409 — масове зняття без підтвердження: тіло відповіді є звітом, показуємо крок підтвердження. Інші помилки — toast. */
  private fail(e: unknown): void {
    this.busy.set(false);
    if (e instanceof HttpErrorResponse && e.status === 409 && (e.error as MilitaryImportReport | null)?.confirmationRequired) {
      const r = e.error as MilitaryImportReport;
      this.checked.set(r);
      this.requireConfirm(r);
      this.confirmed.set(false);
      return;
    }
    const title = e instanceof HttpErrorResponse ? (e.error as { title?: string } | null)?.title : undefined;
    this.toast.error(title || this.i18n.translate('errors.generic'));
  }

  private requireFile(): File | null {
    const file = this.file();
    if (!file) this.fileError.set(this.i18n.translate('military.import.chooseFile'));
    return file;
  }
}
