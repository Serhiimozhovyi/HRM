import { NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AbsenceImportReport, OrgService } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';

/** Код відмови сервера (409) на масове видалення: потрібне підтвердження. */
const MASS_DELETE = 'absence_mass_delete';

/**
 * Імпорт відсутностей (`POST /org/absences/import`, дозвіл `org.import`) у два кроки: «Перевірити» (`dryRun=true`: звіт без змін у даних) і
 * «Застосувати». Якщо файл видалить багато записів (звіт `confirmationRequired` чи відповідь 409 `absence_mass_delete`), застосування
 * вимагає окремого підтвердження (`confirmDeletes=true`).
 */
@Component({
  selector: 'app-absence-import',
  imports: [NgTemplateOutlet, RouterLink, RouterLinkActive, TranslocoPipe, KyivDatePipe, UiPageHeader, UiFormField, UiButton, UiStatusBadge],
  templateUrl: './absence-import.html',
  styleUrl: './org-import.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AbsenceImport {
  private readonly api = inject(OrgService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly file = signal<File | null>(null);
  protected readonly busy = signal(false);
  /** Результат пробного запуску (зміни не застосовано). */
  protected readonly checked = signal<AbsenceImportReport | null>(null);
  /** Результат застосованого імпорту. */
  protected readonly report = signal<AbsenceImportReport | null>(null);
  /** Показати крок підтвердження масового видалення. */
  protected readonly needsConfirm = signal(false);
  protected readonly confirmed = signal(false);
  protected readonly fileError = signal('');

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

  protected check(): void {
    const file = this.requireFile();
    if (!file) return;
    this.busy.set(true);
    this.reset();
    this.api.importAbsences({ body: { file }, dryRun: true }).subscribe({
      next: (report) => {
        this.checked.set(report);
        this.needsConfirm.set(report.confirmationRequired === true);
        this.busy.set(false);
      },
      error: () => this.busy.set(false),
    });
  }

  protected toggleConfirm(event: Event): void {
    this.confirmed.set((event.target as HTMLInputElement).checked);
  }

  protected apply(): void {
    const file = this.requireFile();
    if (!file || !this.checked()) return;
    const needs = this.needsConfirm();
    if (needs && !this.confirmed()) return;
    this.busy.set(true);
    this.api.importAbsences({ body: { file }, ...(needs ? { confirmDeletes: true } : {}) }).subscribe({
      next: (report) => {
        this.report.set(report);
        this.checked.set(null);
        this.needsConfirm.set(false);
        this.confirmed.set(false);
        this.busy.set(false);
        this.toast.success(this.i18n.translate('orgImport.done'));
      },
      error: (e: unknown) => {
        this.busy.set(false);
        // Між перевіркою й застосуванням дані могли змінитися: сервер вимагає підтвердження, показуємо крок підтвердження.
        if (e instanceof HttpErrorResponse && e.status === 409 && (e.error as { code?: string } | null)?.code === MASS_DELETE) {
          this.needsConfirm.set(true);
          this.confirmed.set(false);
        }
      },
    });
  }

  private requireFile(): File | null {
    const file = this.file();
    if (!file) this.fileError.set(this.i18n.translate('orgImport.chooseFile'));
    return file;
  }
}
