import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PublicDocumentDto, PublicQuestionnaireService } from 'portal-api';
import { QDocumentKind } from 'questionnaire';
import { UiButton, UiIcon } from 'ui';
import { problemOf } from '../core/problem';

export const MAX_FILE_BYTES = 20 * 1024 * 1024;
export const ACCEPT = '.pdf,.jpg,.jpeg,.png';

/** Розділ «Документи» (БВ-11): завантаження й видалення скан-копій за видами документів. */
@Component({
  selector: 'portal-documents-step',
  imports: [TranslocoPipe, UiButton, UiIcon],
  template: `
    <ul class="kinds">
      @for (k of kinds(); track k.code) {
        <li class="kind" [attr.data-test]="'kind-' + k.code">
          <div class="head">
            <strong>{{ k.label }}@if (isRequired(k.code)) {<span class="req" aria-hidden="true"> *</span>}</strong>
            @if (isRequired(k.code)) { <span class="need">{{ 'documents.required' | transloco }}</span> }
          </div>
          <ul class="files">
            @for (d of byKind(k.code); track d.fileId) {
              <li [attr.data-test]="'doc-' + k.code">
                <ui-icon name="file-text" />
                <span class="name">{{ d.name }}</span>
                <span class="size">{{ size(d.size) }}</span>
                @if (editable()) {
                  <button uiButton variant="ghost" size="sm" type="button" (click)="remove(d)" data-test="delete-doc"
                          [attr.aria-label]="('documents.delete' | transloco) + ': ' + d.name">
                    <ui-icon name="x" />
                  </button>
                }
              </li>
            }
          </ul>
          @if (merged()[k.code]; as e) { <p class="error" role="alert">{{ e }}</p> }
          @if (editable()) {
            <label class="upload" uiButton [class.busy]="busy() === k.code">
              <ui-icon name="upload" /> {{ (busy() === k.code ? 'documents.uploading' : 'documents.upload') | transloco }}
              <input type="file" [accept]="accept" class="ui-sr-only" [disabled]="busy() !== null"
                     (change)="pick($event, k.code)" [attr.data-test]="'upload-' + k.code" />
            </label>
          }
        </li>
      }
    </ul>
    <p class="hint">{{ 'documents.hint' | transloco }}</p>
  `,
  styles: `
    .kinds { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 12px; }
    .kind { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 12px; display: flex; flex-direction: column; gap: 8px; background: var(--ui-bg-2); }
    .head { display: flex; gap: 8px; align-items: baseline; flex-wrap: wrap; font-size: 13px; }
    .need { font-size: 11px; color: var(--ui-warn); background: var(--ui-warn-2); border-radius: 999px; padding: 1px 8px; }
    .req { color: var(--ui-bad); }
    .files { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; }
    .files li { display: flex; align-items: center; gap: 8px; font-size: 13px; min-width: 0; }
    .name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .size { color: var(--ui-mute); font-size: 12px; white-space: nowrap; }
    .error { color: var(--ui-bad); font-size: 12px; }
    .hint { color: var(--ui-mute); font-size: 12px; margin-top: 12px; }
    .upload { align-self: flex-start; position: relative; }
    .upload:focus-within { box-shadow: var(--ui-focus); }
    .upload.busy { opacity: 0.6; pointer-events: none; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DocumentsStep {
  readonly kinds = input.required<QDocumentKind[]>();
  readonly documents = input.required<PublicDocumentDto[]>();
  /** Коди видів, обов'язкових саме зараз (залежить від типу паспорта в розділі I). */
  readonly requiredKinds = input<readonly string[]>([]);
  readonly editable = input(true);
  /** Помилки надсилання за видом документа. */
  readonly errors = input<Record<string, string>>({});

  readonly uploaded = output<PublicDocumentDto>();
  readonly deleted = output<string>();

  protected readonly accept = ACCEPT;
  protected readonly busy = signal<string | null>(null);

  private readonly api = inject(PublicQuestionnaireService);
  private readonly i18n = inject(TranslocoService);
  private readonly local = signal<Record<string, string>>({});
  /** Локальні помилки завантаження мають пріоритет над помилками надсилання. */
  protected readonly merged = computed(() => ({ ...this.errors(), ...Object.fromEntries(Object.entries(this.local()).filter(([, v]) => v)) }));

  protected isRequired(code: string): boolean { return this.requiredKinds().includes(code); }
  protected byKind(code: string): PublicDocumentDto[] { return this.documents().filter((d) => d.kind === code); }
  protected size(bytes: number | string): string {
    const n = Number(bytes);
    return n >= 1024 * 1024 ? `${(n / 1024 / 1024).toFixed(1)} МБ` : `${Math.max(1, Math.round(n / 1024))} КБ`;
  }

  protected pick(event: Event, kind: string): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;
    if (file.size > MAX_FILE_BYTES) {
      this.setError(kind, this.i18n.translate('documents.tooBig'));
      return;
    }
    this.setError(kind, '');
    this.busy.set(kind);
    this.api.uploadQuestionnaireDocument({ kind, body: { file } }).subscribe({
      next: (doc) => { this.busy.set(null); this.uploaded.emit(doc); },
      error: (e) => {
        this.busy.set(null);
        this.setError(kind, problemOf(e).title ?? this.i18n.translate('errors.generic'));
      },
    });
  }

  protected remove(doc: PublicDocumentDto): void {
    this.api.deleteQuestionnaireDocument({ fileId: doc.fileId }).subscribe({
      next: () => this.deleted.emit(doc.fileId),
      error: (e) => this.setError(doc.kind, problemOf(e).title ?? this.i18n.translate('errors.generic')),
    });
  }

  private setError(kind: string, message: string): void {
    this.local.update((m) => ({ ...m, [kind]: message }));
  }
}
