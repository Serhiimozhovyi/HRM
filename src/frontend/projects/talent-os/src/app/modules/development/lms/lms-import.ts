import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningImportReportDto } from 'api';
import { UiButton, UiDrawer, UiFormField, UiToastService } from 'ui';
import { saveFile, toCsv } from '../../../core/csv';
import { ADMIN_STYLES, errorTitle, quiet } from '../admin/admin-common';
import { LmsReport } from './lms-report';

const MAX_BYTES = 10 * 1024 * 1024;
/** Зразки з вигаданими даними: назви колонок такі, як їх читає сервер. */
const SAMPLES = {
  courses: [['ext_ref', 'title', 'direction', 'format', 'hours', 'url', 'active'], ['COURSE-1', 'Приклад курсу', 'safety', 'online', 2, 'https://example.com/course-1', 'так']],
  completions: [['course_ext_ref', 'learner', 'completed_on', 'score', 'hours'], ['COURSE-1', '000001', '15.01.2026', 90, 2]],
};
export type Dataset = keyof typeof SAMPLES;

/** Тіло 409 «потрібне підтвердження архівування» — той самий звіт. */
export function reportOf(e: unknown): LearningImportReportDto | null {
  const body = e instanceof HttpErrorResponse && e.status === 409 ? (e.error as LearningImportReportDto | null) : null;
  return body?.confirmationRequired ? body : null;
}

/** Завантаження файла з LMS: перевірка без змін, звіт, застосування. Якщо файл архівує багато курсів, потрібна окрема згода. */
@Component({
  selector: 'app-lms-import',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, LmsReport],
  template: `
    <ui-drawer [title]="'devAdmin.lms.import.title' | transloco" [subtitle]="'devAdmin.lms.import.subtitle' | transloco" [width]="640" (closed)="closed.emit()">
      <form class="form" id="lms-form" (submit)="$event.preventDefault(); send(true)" data-test="lms-form">
        <ui-form-field #f [label]="'devAdmin.lms.import.file' | transloco" [required]="true" [hint]="'devAdmin.lms.import.fileHint' | transloco" [error]="fileError()">
          <input [id]="f.controlId" type="file" accept=".xlsx,.csv" [disabled]="busy()" (change)="pick($any($event.target).files?.[0] ?? null)" data-test="lms-file" />
        </ui-form-field>
        @if (csv()) {
          <ui-form-field #d [label]="'devAdmin.lms.import.dataset' | transloco">
            <select [id]="d.controlId" [disabled]="busy()" (change)="dataset.set($any($event.target).value); report.set(null)" data-test="lms-dataset">
              @for (x of datasets; track x) { <option [value]="x" [selected]="x === dataset()">{{ 'devAdmin.lms.import.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
        }
        <p class="note">{{ 'devAdmin.lms.import.snapshot' | transloco }}</p>
        <p class="row note">{{ 'devAdmin.lms.import.samples' | transloco }}
          @for (x of datasets; track x) { <button uiButton variant="ghost" size="sm" type="button" (click)="sample(x)" [attr.data-test]="'sample-' + x">{{ 'devAdmin.lms.import.' + x | transloco }}</button> }</p>
        @if (report(); as r) {
          <app-lms-report [report]="r" />
          @if (r.confirmationRequired) {
            <label class="check warn"><input type="checkbox" [checked]="confirmed()" (change)="confirmed.set($any($event.target).checked)" data-test="lms-confirm" />{{ 'devAdmin.lms.confirmArchive' | transloco: { n: r.archived } }}</label>
          }
        }
        @if (error()) { <p class="err" role="alert" data-test="lms-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        @if (report(); as r) { <button uiButton variant="primary" type="button" [disabled]="busy() || (r.confirmationRequired && !confirmed())" (click)="send(false)" data-test="lms-apply">{{ 'devAdmin.lms.import.apply' | transloco }}</button> }
        @else { <button uiButton variant="primary" type="submit" form="lms-form" [disabled]="busy() || !file()" data-test="lms-check">{{ (busy() ? 'devAdmin.lms.busy' : 'devAdmin.lms.import.check') | transloco }}</button> }
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: ADMIN_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LmsImport {
  readonly closed = output<void>();
  readonly applied = output<LearningImportReportDto>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly datasets: Dataset[] = ['courses', 'completions'];
  protected readonly file = signal<File | null>(null);
  protected readonly fileError = signal('');
  protected readonly dataset = signal<Dataset>('courses');
  protected readonly csv = computed(() => /\.csv$/i.test(this.file()?.name ?? ''));
  /** Звіт перевірки саме цього файла: зміна файла чи набору його скидає. */
  protected readonly report = signal<LearningImportReportDto | null>(null);
  protected readonly confirmed = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected pick(f: File | null): void {
    const problem = !f ? '' : !/\.(xlsx|csv)$/i.test(f.name) ? 'fileType' : f.size > MAX_BYTES ? 'fileSize' : '';
    this.fileError.set(problem ? this.i18n.translate(`devAdmin.lms.import.${problem}`) : '');
    this.file.set(problem ? null : f);
    this.report.set(null);
    this.confirmed.set(false);
    this.error.set('');
  }

  protected sample(x: Dataset): void { saveFile(toCsv(SAMPLES[x]), `lms-${x}.csv`, 'text/csv;charset=utf-8'); }

  protected send(dryRun: boolean): void {
    const file = this.file();
    if (!file || this.busy() || (!dryRun && !this.report())) return;
    this.busy.set(true);
    this.error.set('');
    this.api.importLms({ dataset: this.csv() ? this.dataset() : undefined, dryRun, confirmArchive: !dryRun && this.confirmed(), body: { file } }, quiet()).subscribe({
      next: (r) => {
        this.busy.set(false);
        if (dryRun) { this.report.set(r); return; }
        this.toast.success(this.i18n.translate('devAdmin.lms.import.applied'));
        this.applied.emit(r);
      },
      error: (e: unknown) => {
        this.busy.set(false);
        const r = reportOf(e);
        if (r) { this.confirmed.set(false); this.report.set(r); return; }
        this.error.set(errorTitle(e) ?? this.i18n.translate('devAdmin.failed'));
      },
    });
  }
}
