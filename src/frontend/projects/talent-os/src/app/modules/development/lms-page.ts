import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningExchangeDto, LearningImportReportDto, LearningLmsStatusDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { saveBlob } from '../portal/questionnaire-common';
import { DEV_STYLES, errorTitle, num, quiet } from './development-common';
import { DevelopmentFeatures } from './development-features';

/**
 * «LMS» (`/development/lms`, дозвіл `development.lms.import`): адаптер і лічильники, імпорт файлу (`.xlsx`/`.csv`) у два кроки (пробний запуск, потім застосування;
 * масове архівування курсів вимагає підтвердження), синхронізація адаптера, «Очікує запису в LMS» з вивантаженням і «Внесено в LMS», журнал обмінів.
 * Звіт містить лише номери рядків і коди помилок, без значень.
 */
@Component({
  selector: 'app-lms-page',
  imports: [NgTemplateOutlet, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiFormField, UiEmptyState, UiStatusBadge, UiIcon],
  template: `
    <ui-page-header [title]="'development.lms.title' | transloco" [subtitle]="'development.lms.subtitle' | transloco" />
    @if (off()) {
      <ui-empty-state icon="info" [title]="'development.off.title' | transloco" [description]="'development.off.text' | transloco" data-test="lms-off" />
    } @else {
      @if (status(); as s) {
        <section class="card" data-test="lms-status">
          <h2>{{ 'development.lms.status.title' | transloco }}</h2>
          <div class="row">
            <span>{{ 'development.lms.status.adapter' | transloco }}: <b class="ui-mono" data-test="lms-adapter">{{ s.adapter }}</b></span>
            <ui-status-badge [tone]="s.syncOn ? 'ok' : 'neutral'" data-test="lms-sync">{{ (s.syncOn ? 'development.lms.status.syncOn' : 'development.lms.status.syncOff') | transloco }}</ui-status-badge>
            @if (s.pullCourses || s.pullCompletions) {
              <button uiButton size="sm" type="button" [disabled]="busy()" (click)="pull(false)" data-test="lms-pull"><ui-icon name="refresh" /> {{ 'development.lms.status.pull' | transloco }}</button>
            }
          </div>
          <div class="chips">
            <span class="chip" data-test="cnt-pending">{{ 'development.lms.status.pending' | transloco }}: {{ num(s.pending) }}</span>
            <span class="chip" [class.bad]="num(s.failed) > 0" data-test="cnt-failed">{{ 'development.lms.status.failed' | transloco }}: {{ num(s.failed) }}</span>
            <span class="chip" [class.warn]="num(s.noLearner) > 0" data-test="cnt-no-learner">{{ 'development.lms.status.noLearner' | transloco }}: {{ num(s.noLearner) }}</span>
            <span class="chip" data-test="cnt-unenrol">{{ 'development.lms.status.unenrol' | transloco }}: {{ num(s.unenrolPending) }}</span>
          </div>
        </section>
      }

      <section class="card" data-test="lms-import">
        <h2>{{ 'development.lms.import.title' | transloco }}</h2>
        <form class="form" (submit)="$event.preventDefault(); check()">
          <ui-form-field #f [label]="'development.lms.import.file' | transloco" [error]="fileError()">
            <input [id]="f.controlId" type="file" accept=".xlsx,.csv,text/csv,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" (change)="pick($event)" data-test="lms-file" />
          </ui-form-field>
          <ui-form-field #d [label]="'development.lms.import.dataset' | transloco" [hint]="'development.lms.import.datasetHint' | transloco">
            <select [id]="d.controlId" (change)="dataset.set($any($event.target).value)" data-test="lms-dataset">
              <option value="">{{ 'development.lms.import.datasetAuto' | transloco }}</option>
              <option value="courses">{{ 'development.lms.import.datasetCourses' | transloco }}</option>
              <option value="completions">{{ 'development.lms.import.datasetCompletions' | transloco }}</option>
            </select>
          </ui-form-field>
          <p class="mute small">{{ 'development.lms.import.hint' | transloco }} <a href="samples/lms.xlsx" download data-test="lms-sample">{{ 'development.lms.import.sample' | transloco }}</a></p>
          <div class="row">
            <button uiButton variant="secondary" type="submit" [disabled]="busy()" data-test="lms-check">{{ 'development.lms.import.check' | transloco }}</button>
            <button uiButton variant="primary" type="button" [disabled]="busy() || !checked() || (needsConfirm() && !confirmed())" (click)="apply()" data-test="lms-apply">{{ 'development.lms.import.apply' | transloco }}</button>
          </div>
        </form>
        @if (needsConfirm()) {
          <div class="notice warn" role="alert" data-test="lms-confirm">
            <div>
              <strong>{{ 'development.lms.import.confirmTitle' | transloco }}</strong>
              <p data-test="lms-confirm-text">{{ 'development.lms.import.confirmText' | transloco: { n: archivedCount() } }}</p>
              <label class="check"><input type="checkbox" [checked]="confirmed()" (change)="confirmed.set($any($event.target).checked)" data-test="lms-confirm-check" /> {{ 'development.lms.import.confirmCheck' | transloco }}</label>
            </div>
          </div>
        }
        @if (checked(); as r) {
          <p class="mute small" data-test="lms-dry-note">{{ 'development.lms.import.dryNote' | transloco }}</p>
          <div class="counts" data-test="lms-check-report">
            <ng-container *ngTemplateOutlet="counts; context: { $implicit: r }" />
          </div>
        }
        @if (report(); as r) {
          <div class="counts" data-test="lms-report">
            <ng-container *ngTemplateOutlet="counts; context: { $implicit: r }" />
          </div>
        }
        <ng-template #counts let-r>
          <ui-status-badge tone="ok">{{ 'development.lms.report.created' | transloco }}: <span data-test="cnt-created">{{ num(r.created) }}</span></ui-status-badge>
          <ui-status-badge tone="accent">{{ 'development.lms.report.updated' | transloco }}: <span data-test="cnt-updated">{{ num(r.updated) }}</span></ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'development.lms.report.unchanged' | transloco }}: <span data-test="cnt-unchanged">{{ num(r.unchanged) }}</span></ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'development.lms.report.archived' | transloco }}: <span data-test="cnt-archived">{{ num(r.archived) }}</span></ui-status-badge>
          <ui-status-badge tone="neutral">{{ 'development.lms.report.restored' | transloco }}: <span data-test="cnt-restored">{{ num(r.restored) }}</span></ui-status-badge>
          <ui-status-badge [tone]="r.errors.length ? 'bad' : 'neutral'">{{ 'development.lms.report.rejected' | transloco }}: <span data-test="cnt-rejected">{{ num(r.rejected) }}</span></ui-status-badge>
          @if (r.errors.length) {
            <table class="t" data-test="lms-errors">
              <caption class="ui-sr-only">{{ 'development.lms.report.errors' | transloco }}</caption>
              <thead><tr><th scope="col">{{ 'development.lms.report.sheet' | transloco }}</th><th scope="col">{{ 'development.lms.report.row' | transloco }}</th><th scope="col">{{ 'development.lms.report.code' | transloco }}</th></tr></thead>
              <tbody>@for (e of r.errors; track $index) { <tr data-test="lms-error"><td>{{ e.sheet }}</td><td class="ui-mono">{{ e.row }}</td><td>{{ errorLabel(e.code) }}</td></tr> }</tbody>
            </table>
          }
        </ng-template>
      </section>

      <section class="card" data-test="lms-enrol">
        <h2>{{ 'development.lms.enrol.title' | transloco }}</h2>
        <p class="mute small">{{ 'development.lms.enrol.hint' | transloco }}</p>
        <div class="row">
          <ui-form-field #k [label]="'development.lms.enrol.kind' | transloco">
            <select [id]="k.controlId" (change)="kind.set($any($event.target).value)" data-test="enrol-kind">
              <option value="enrol">{{ 'development.lms.enrol.enrol' | transloco }}</option>
              <option value="unenrol">{{ 'development.lms.enrol.unenrol' | transloco }}</option>
            </select>
          </ui-form-field>
          <button uiButton type="button" [disabled]="busy()" (click)="exportPending()" data-test="enrol-export"><ui-icon name="download" /> {{ 'development.lms.enrol.export' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="busy() || pendingCount() === 0" (click)="markDone()" data-test="enrol-done">{{ 'development.lms.enrol.markDone' | transloco: { n: pendingCount() } }}</button>
        </div>
      </section>

      <section class="card" data-test="lms-exchanges">
        <h2>{{ 'development.lms.exchanges.title' | transloco }}</h2>
        @if (exchanges().length === 0) { <p class="mute">{{ 'development.lms.exchanges.empty' | transloco }}</p> } @else {
          <table class="t">
            <caption class="ui-sr-only">{{ 'development.lms.exchanges.title' | transloco }}</caption>
            <thead><tr>
              <th scope="col">{{ 'development.lms.exchanges.at' | transloco }}</th><th scope="col">{{ 'development.lms.exchanges.kind' | transloco }}</th>
              <th scope="col">{{ 'development.lms.exchanges.adapter' | transloco }}</th>
              <th scope="col" class="num">{{ 'development.lms.report.created' | transloco }}</th><th scope="col" class="num">{{ 'development.lms.report.updated' | transloco }}</th>
              <th scope="col" class="num">{{ 'development.lms.report.archived' | transloco }}</th><th scope="col" class="num">{{ 'development.lms.report.rejected' | transloco }}</th>
            </tr></thead>
            <tbody>
              @for (x of exchanges(); track x.id) {
                <tr data-test="exchange-row">
                  <td class="ui-mono">{{ x.startedAt | kyivDate: true }}@if (x.dryRun) { <span class="chip"> {{ 'development.lms.exchanges.dry' | transloco }}</span> }</td>
                  <td>{{ 'development.lms.exchangeKind.' + x.kind | transloco }}</td><td>{{ x.adapter }}</td>
                  <td class="num">{{ num(x.created) }}</td><td class="num">{{ num(x.updated) }}</td><td class="num">{{ num(x.archived) }}</td><td class="num">{{ num(x.rejected) }}</td>
                </tr>
              }
            </tbody>
          </table>
          @if (nextCursor()) { <button uiButton size="sm" variant="ghost" type="button" (click)="loadExchanges(false)" data-test="exchanges-more">{{ 'development.more' | transloco }}</button> }
        }
      </section>
    }
  `,
  styles: `${DEV_STYLES} :host { display: block; } section.card { margin-bottom: 16px; max-width: 980px; } .form { display: flex; flex-direction: column; gap: 12px; max-width: 560px; }
    .counts { display: flex; gap: 8px; flex-wrap: wrap; align-items: center; } .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .notice p { margin: 4px 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LmsPage implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly features = inject(DevelopmentFeatures);

  protected readonly num = num;
  protected readonly off = signal(false);
  protected readonly status = signal<LearningLmsStatusDto | null>(null);
  protected readonly exchanges = signal<LearningExchangeDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly file = signal<File | null>(null);
  protected readonly dataset = signal('');
  protected readonly fileError = signal('');
  protected readonly busy = signal(false);
  protected readonly checked = signal<LearningImportReportDto | null>(null);
  protected readonly report = signal<LearningImportReportDto | null>(null);
  protected readonly needsConfirm = signal(false);
  protected readonly confirmed = signal(false);
  protected readonly archivedCount = signal(0);
  protected readonly kind = signal('enrol');
  protected readonly pendingCount = computed(() => {
    const s = this.status();
    return s ? num(this.kind() === 'unenrol' ? s.unenrolPending : s.pending) : 0;
  });

  ngOnInit(): void { this.refresh(); }

  private refresh(): void {
    this.api.getLmsStatus({}, quiet()).subscribe({
      next: (s) => this.status.set(s),
      error: (e) => { if (e instanceof HttpErrorResponse && e.status === 404) { this.off.set(true); this.features.markOff(); } },
    });
    this.loadExchanges(true);
  }

  protected loadExchanges(reset: boolean): void {
    this.api.listLmsExchanges({ ...(!reset && this.nextCursor() ? { cursor: this.nextCursor()! } : {}) }, quiet()).subscribe({
      next: (p) => { this.exchanges.update((l) => (reset ? p.items : [...l, ...p.items])); this.nextCursor.set(p.nextCursor); },
      error: () => undefined,
    });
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
    const key = `development.lms.errorCode.${code}`;
    const text = this.i18n.translate(key);
    return text === key ? code : text;
  }

  private mode: 'import' | 'pull' = 'import';

  private requireFile(): File | null {
    const f = this.file();
    if (!f) this.fileError.set(this.i18n.translate('development.lms.import.chooseFile'));
    return f;
  }

  protected check(): void {
    this.mode = 'import';
    const file = this.requireFile();
    if (!file) return;
    this.busy.set(true);
    this.reset();
    this.api.importLms({ body: { file }, dryRun: true, ...(this.dataset() ? { dataset: this.dataset() } : {}) }, quiet()).subscribe({
      next: (r) => { this.checked.set(r); this.requireConfirm(r); this.busy.set(false); },
      error: (e) => this.fail(e),
    });
  }

  protected apply(): void {
    if (this.mode === 'pull') { if (this.confirmed()) this.pull(true); return; }
    const file = this.requireFile();
    if (!file || !this.checked()) return;
    const needs = this.needsConfirm();
    if (needs && !this.confirmed()) return;
    this.busy.set(true);
    this.api.importLms({ body: { file }, ...(this.dataset() ? { dataset: this.dataset() } : {}), ...(needs ? { confirmArchive: true } : {}) }, quiet()).subscribe({
      next: (r) => {
        this.report.set(r);
        this.checked.set(null);
        this.needsConfirm.set(false);
        this.confirmed.set(false);
        this.busy.set(false);
        this.toast.success(this.i18n.translate('development.lms.import.done'));
        this.refresh();
      },
      error: (e) => this.fail(e),
    });
  }

  protected pull(confirm: boolean): void {
    this.mode = 'pull';
    this.busy.set(true);
    this.reset();
    this.api.pullLms({ ...(confirm ? { confirmArchive: true } : {}) }, quiet()).subscribe({
      next: (r) => { this.report.set(r); this.busy.set(false); this.toast.success(this.i18n.translate('development.lms.status.pulled')); this.refresh(); },
      error: (e) => this.fail(e),
    });
  }

  private requireConfirm(r: LearningImportReportDto): void {
    this.needsConfirm.set(r.confirmationRequired === true);
    this.archivedCount.set(num(r.archived));
  }

  /** 409 — масове архівування без підтвердження: тіло відповіді є звітом, показуємо крок підтвердження. Інші помилки — toast. */
  private fail(e: unknown): void {
    this.busy.set(false);
    if (e instanceof HttpErrorResponse && e.status === 409 && (e.error as LearningImportReportDto | null)?.confirmationRequired) {
      const r = e.error as LearningImportReportDto;
      this.checked.set(r);
      this.requireConfirm(r);
      this.confirmed.set(false);
      return;
    }
    this.toast.error(errorTitle(e) ?? this.i18n.translate('errors.generic'));
  }

  protected exportPending(): void {
    this.busy.set(true);
    this.api.exportLmsPendingEnrolments({ kind: this.kind() }).subscribe({
      next: (body) => { this.busy.set(false); saveBlob(body, `lms-pending-${this.kind()}.xlsx`); },
      error: () => this.busy.set(false),
    });
  }

  protected markDone(): void {
    this.busy.set(true);
    this.api.markLmsEnrolmentsDone({ body: { kind: this.kind(), ids: null } }).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.toast.success(this.i18n.translate('development.lms.enrol.done', { n: num(r.marked) }));
        this.refresh();
      },
      error: () => this.busy.set(false),
    });
  }
}
