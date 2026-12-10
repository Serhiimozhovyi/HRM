import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ImportReport, OrgService } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';

@Component({
  selector: 'app-org-import',
  imports: [RouterLink, RouterLinkActive, TranslocoPipe, UiPageHeader, UiFormField, UiButton, UiStatusBadge],
  templateUrl: './org-import.html',
  styleUrl: './org-import.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OrgImport {
  private readonly api = inject(OrgService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly file = signal<File | null>(null);
  protected readonly uploading = signal(false);
  protected readonly report = signal<ImportReport | null>(null);
  protected readonly created = computed(() => this.sum('created'));
  protected readonly updated = computed(() => this.sum('updated'));
  protected readonly fileError = signal('');

  protected pick(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.file.set(input.files?.item(0) ?? null);
    this.fileError.set('');
  }

  protected upload(): void {
    const file = this.file();
    if (!file) {
      this.fileError.set(this.i18n.translate('orgImport.chooseFile'));
      return;
    }
    this.uploading.set(true);
    this.api.importOrg({ body: { file } }).subscribe({
      next: (report) => {
        this.report.set(report);
        this.uploading.set(false);
        this.toast.success(this.i18n.translate('orgImport.done'));
      },
      error: () => this.uploading.set(false),
    });
  }

  private sum(key: 'created' | 'updated'): number {
    return (this.report()?.sheets ?? []).reduce((n, s) => n + Number(s[key]), 0);
  }
}
