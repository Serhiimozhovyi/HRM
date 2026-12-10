import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ImportReport, OrgService } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';

/** Код відмови сервера (409) на масове видалення строкових умов (аркуш `employment_terms`). */
const MASS_DELETE = 'employment_term_mass_delete';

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
  protected readonly termsDeleted = computed(() => Number(this.report()?.termsDeleted ?? 0));
  protected readonly fileError = signal('');
  /** Аркуш `employment_terms` видалить багато строкових умов: сервер відповів 409 `employment_term_mass_delete`, потрібне підтвердження. */
  protected readonly needsConfirm = signal(false);
  protected readonly confirmed = signal(false);

  protected pick(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.file.set(input.files?.item(0) ?? null);
    this.fileError.set('');
    this.needsConfirm.set(false);
    this.confirmed.set(false);
  }

  protected upload(): void {
    const file = this.file();
    if (!file) {
      this.fileError.set(this.i18n.translate('orgImport.chooseFile'));
      return;
    }
    const confirm = this.needsConfirm();
    if (confirm && !this.confirmed()) return;
    this.uploading.set(true);
    this.api.importOrg({ body: { file }, ...(confirm ? { confirmDeletes: true } : {}) }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (report) => {
        this.report.set(report);
        this.needsConfirm.set(false);
        this.confirmed.set(false);
        this.uploading.set(false);
        this.toast.success(this.i18n.translate('orgImport.done'));
      },
      error: (e: unknown) => {
        this.uploading.set(false);
        const body = e instanceof HttpErrorResponse ? (e.error as { code?: string; title?: string } | null) : null;
        if (e instanceof HttpErrorResponse && e.status === 409 && body?.code === MASS_DELETE) {
          this.needsConfirm.set(true);
          this.confirmed.set(false);
        } else {
          this.toast.error(body?.title || this.i18n.translate('errors.generic'));
        }
      },
    });
  }

  protected toggleConfirm(event: Event): void { this.confirmed.set((event.target as HTMLInputElement).checked); }

  private sum(key: 'created' | 'updated'): number {
    return (this.report()?.sheets ?? []).reduce((n, s) => n + Number(s[key]), 0);
  }
}
