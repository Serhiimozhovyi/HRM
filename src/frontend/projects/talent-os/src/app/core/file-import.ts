import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { Observable } from 'rxjs';
import { UiButton, UiEmptyState, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from './format/format.pipes';

type Num = number | string;
export interface FileImportError { row: Num; extRef: string; code: string }
export interface FileImportReport { dryRun: boolean; applied: boolean; rows: Num; people: Num; existing: Num; lost: Num; rejected: Num; errors: FileImportError[]; periods: string[] }
export interface FileImportRun { id: string; startedAt: string; dryRun: boolean; applied: boolean; rows: Num; people: Num; rejected: Num; errors: FileImportError[]; periods: string[]; test?: boolean }
export interface FileImportApi {
  send(file: File, options: { dryRun?: true; confirmDeletes?: true }): Observable<FileImportReport>;
  history(): Observable<FileImportRun[]>;
  template(): Observable<unknown>;
  templateName: string;
}

const MAX_BYTES = 20 * 1024 * 1024;

/**
 * Завантаження файлу «все або нічого»: «Перевірити» — пробний запуск, «Застосувати» — запис. Хоч одна помилка рядка — застосувати не можна. Якщо зникає
 * багато наявних рядків, сервер відповідає 409 і просить підтвердження. Тексти розділу — `<prefix>.hint` і `<prefix>.codes.*`, решта спільна.
 */
@Component({
  selector: 'app-file-import',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiEmptyState, UiFormField, UiStatusBadge],
  template: `
    @if (off()) { <ui-empty-state icon="info" [title]="'fileImport.off' | transloco" data-test="import-off" /> } @else {
      <form class="form" (submit)="$event.preventDefault(); check()">
        <ui-form-field #f [label]="'fileImport.file' | transloco" [error]="fileError()">
          <input [id]="f.controlId" type="file" accept=".xlsx,.json" [disabled]="busy()" (change)="pick($event)" data-test="import-file" />
        </ui-form-field>
        <p class="mute">{{ prefix() + '.hint' | transloco }} {{ 'fileImport.allOrNothing' | transloco }}
          <button type="button" class="link" (click)="template()" data-test="import-template">{{ 'fileImport.template' | transloco }}</button></p>
        @if (failed(); as e) { <p class="err" role="alert" data-test="import-error">{{ e }}</p> }
        @if (lost(); as l) {
          <section class="confirm" role="alert" data-test="import-confirm">
            <p>{{ 'fileImport.confirmText' | transloco: l }}</p>
            <label class="row"><input type="checkbox" [checked]="confirmed()" (change)="confirmed.set($any($event.target).checked)" data-test="import-confirm-check" /> {{ 'fileImport.confirmCheck' | transloco }}</label>
          </section>
        }
        <div class="row">
          <button uiButton type="submit" [disabled]="busy()" data-test="import-check">{{ (busy() ? 'fileImport.busy' : 'fileImport.check') | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="busy() || !ready() || (lost() !== null && !confirmed())" (click)="apply()" data-test="import-apply">{{ 'fileImport.apply' | transloco }}</button>
        </div>
      </form>

      @if (report(); as r) {
        <section class="block" aria-live="polite" data-test="import-report">
          <h2>{{ (r.applied ? 'fileImport.applied' : n(r.rejected) ? 'fileImport.rejectedTitle' : 'fileImport.checked') | transloco }}</h2>
          <div class="row">
            <ui-status-badge tone="neutral">{{ 'fileImport.periods' | transloco }}: {{ periods(r.periods) }}</ui-status-badge>
            <ui-status-badge tone="accent">{{ 'fileImport.rows' | transloco }}: {{ n(r.rows) }}</ui-status-badge>
            <ui-status-badge tone="accent">{{ 'fileImport.people' | transloco }}: {{ n(r.people) }}</ui-status-badge>
            <ui-status-badge [tone]="n(r.lost) ? 'warn' : 'neutral'">{{ 'fileImport.lost' | transloco: { existing: n(r.existing), lost: n(r.lost) } }}</ui-status-badge>
            <ui-status-badge [tone]="n(r.rejected) ? 'bad' : 'ok'">{{ 'fileImport.rejected' | transloco }}: {{ n(r.rejected) }}</ui-status-badge>
          </div>
          @if (r.errors.length) {
            <table>
              <caption class="ui-sr-only">{{ 'fileImport.rejected' | transloco }}</caption>
              <thead><tr><th scope="col">{{ 'fileImport.row' | transloco }}</th><th scope="col">{{ 'fileImport.extRef' | transloco }}</th><th scope="col">{{ 'fileImport.error' | transloco }}</th></tr></thead>
              <tbody>@for (e of r.errors; track $index) { <tr data-test="import-row-error"><td>{{ e.row }}</td><td>{{ e.extRef || '—' }}</td><td>{{ code(e.code) }}</td></tr> }</tbody>
            </table>
          }
        </section>
      }

      <section class="block" data-test="import-history">
        <h2>{{ 'fileImport.history' | transloco }}</h2>
        @if (historyFailed()) { <p class="err" role="alert">{{ 'fileImport.historyFailed' | transloco }}</p> }
        @else if (!history().length) { <p class="mute">{{ 'fileImport.noHistory' | transloco }}</p> } @else {
          <table>
            <caption class="ui-sr-only">{{ 'fileImport.history' | transloco }}</caption>
            <thead><tr>@for (c of ['at', 'result', 'periods', 'rows', 'people', 'rejected']; track c) { <th scope="col">{{ 'fileImport.' + c | transloco }}</th> }</tr></thead>
            <tbody>
              @for (h of history(); track h.id) {
                <tr data-test="import-history-row">
                  <td>{{ h.startedAt | kyivDate: true }}@if (h.test) { <span class="mute"> {{ 'fileImport.testData' | transloco }}</span> }</td>
                  <td>{{ (h.applied ? 'fileImport.resultApplied' : h.dryRun ? 'fileImport.resultDry' : 'fileImport.resultRejected') | transloco }}</td>
                  <td>{{ periods(h.periods) }}</td><td>{{ n(h.rows) }}</td><td>{{ n(h.people) }}</td>
                  <td>{{ n(h.rejected) }}
                    @if (h.errors.length) { <button type="button" class="link" [attr.aria-expanded]="open() === h.id" (click)="open.set(open() === h.id ? '' : h.id)" data-test="import-history-errors">{{ (open() === h.id ? 'fileImport.hideErrors' : 'fileImport.showErrors') | transloco }}</button> }
                  </td>
                </tr>
                @if (open() === h.id) {
                  <tr><td colspan="6"><ul>@for (e of h.errors; track $index) { <li>{{ 'fileImport.rowLine' | transloco: { row: e.row } }}{{ e.extRef ? ', ' + e.extRef : '' }}: {{ code(e.code) }}</li> }</ul></td></tr>
                }
              }
            </tbody>
          </table>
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
export class FileImport implements OnInit {
  readonly api = input.required<FileImportApi>();
  readonly prefix = input.required<string>();
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly file = signal<File | null>(null);
  protected readonly fileError = signal('');
  protected readonly busy = signal(false);
  protected readonly off = signal(false);
  protected readonly failed = signal('');
  protected readonly report = signal<FileImportReport | null>(null);
  /** Пробний запуск без помилок: файл можна застосувати. */
  protected readonly ready = signal(false);
  protected readonly lost = signal<{ lost: number; existing: number } | null>(null);
  protected readonly confirmed = signal(false);
  protected readonly history = signal<FileImportRun[]>([]);
  protected readonly historyFailed = signal(false);
  protected readonly open = signal('');

  ngOnInit(): void { this.loadHistory(); }

  protected n(v: Num): number { return Number(v); }
  protected periods(list: readonly string[]): string { return list.length ? list.map((p) => (p.length === 7 ? `${p.slice(5)}.${p.slice(0, 4)}` : p)).join(', ') : '—'; }

  protected code(code: string): string {
    const key = `${this.prefix()}.codes.${code}`;
    const text = this.i18n.translate(key);
    return text === key ? this.i18n.translate('fileImport.otherError') : text;
  }

  protected pick(event: Event): void {
    this.file.set((event.target as HTMLInputElement).files?.item(0) ?? null);
    this.reset();
  }

  protected check(): void {
    const file = this.file();
    if (this.busy()) return;
    if (!file) { this.fileError.set(this.i18n.translate('fileImport.chooseFile')); return; }
    if (file.size > MAX_BYTES) { this.fileError.set(this.i18n.translate('fileImport.tooBig')); return; }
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
    this.api().send(file, options).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.reset();
        this.report.set(r);
        this.ready.set(r.dryRun && this.n(r.rejected) === 0);
        if (r.applied) this.toast.success(this.i18n.translate('fileImport.done'));
        this.loadHistory();
      },
      error: (e: unknown) => {
        this.busy.set(false);
        const body = e instanceof HttpErrorResponse ? (e.error as { code?: string; title?: string; detail?: string; lost?: number; existing?: number } | null) : null;
        if (body?.code === 'confirmation_required') {
          this.lost.set({ lost: Number(body.lost), existing: Number(body.existing) });
          this.confirmed.set(false);
        } else if (body?.code === 'feature_disabled') this.off.set(true);
        else this.failed.set(body?.title || this.i18n.translate(e instanceof HttpErrorResponse && e.status === 0 ? 'errors.network' : 'errors.generic'));
      },
    });
  }

  protected template(): void {
    this.api().template().subscribe({
      next: (body) => {
        const url = URL.createObjectURL(body as Blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = this.api().templateName;
        a.click();
        URL.revokeObjectURL(url);
      },
      // Тіло помилки прийшло б файлом, тож показуємо загальний текст.
      error: () => this.failed.set(this.i18n.translate('errors.generic')),
    });
  }

  private loadHistory(): void {
    this.api().history().subscribe({
      next: (l) => { this.history.set(l); this.historyFailed.set(false); },
      error: (e: unknown) => {
        if (e instanceof HttpErrorResponse && (e.error as { code?: string } | null)?.code === 'feature_disabled') this.off.set(true);
        else this.historyFailed.set(true);
      },
    });
  }

  private reset(): void {
    this.fileError.set(''); this.failed.set(''); this.report.set(null); this.ready.set(false); this.lost.set(null); this.confirmed.set(false);
  }
}
