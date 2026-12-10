import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AbsenceImportReport, OrgService } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';

/** Імпорт відсутностей (`POST /org/absences/import`, дозвіл `org.import`): файл `.xlsx`, звіт зі створеними/оновленими/видаленими й помилками рядків. */
@Component({
  selector: 'app-absence-import',
  imports: [RouterLink, RouterLinkActive, TranslocoPipe, KyivDatePipe, UiPageHeader, UiFormField, UiButton, UiStatusBadge],
  templateUrl: './absence-import.html',
  styleUrl: './org-import.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AbsenceImport {
  private readonly api = inject(OrgService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly file = signal<File | null>(null);
  protected readonly uploading = signal(false);
  protected readonly report = signal<AbsenceImportReport | null>(null);
  protected readonly fileError = signal('');

  protected pick(event: Event): void {
    this.file.set((event.target as HTMLInputElement).files?.item(0) ?? null);
    this.fileError.set('');
  }

  protected upload(): void {
    const file = this.file();
    if (!file) {
      this.fileError.set(this.i18n.translate('orgImport.chooseFile'));
      return;
    }
    this.uploading.set(true);
    this.report.set(null);
    this.api.importAbsences({ body: { file } }).subscribe({
      next: (report) => {
        this.report.set(report);
        this.uploading.set(false);
        this.toast.success(this.i18n.translate('orgImport.done'));
      },
      error: () => this.uploading.set(false),
    });
  }
}
