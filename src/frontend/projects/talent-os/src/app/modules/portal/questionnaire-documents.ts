import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { FilesService, QuestionnaireDocumentDto } from 'api';
import { UiButton, UiIcon } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { PERMISSIONS } from '../../core/permissions';
import { saveBlob } from './questionnaire-common';

/** Документи анкети (паспорт, ID-картка, РНОКПП); завантаження — `files.read`, доступ перевіряє політика Files. */
@Component({
  selector: 'app-questionnaire-documents',
  imports: [TranslocoPipe, UiButton, UiIcon, HasPermissionDirective],
  template: `
    @for (d of documents(); track d.fileId) {
      <div class="doc" data-test="document">
        <ui-icon name="file-text" />
        <span class="name">{{ 'questionnaire.documentKind.' + d.kind | transloco }}: {{ d.name }}</span>
        <button *hasPermission="perms.filesRead" uiButton size="sm" type="button" (click)="download(d)" data-test="download-doc">
          <ui-icon name="download" /> {{ 'candidates.download' | transloco }}
        </button>
      </div>
    } @empty { <p class="ui-mute">{{ 'questionnaire.noDocuments' | transloco }}</p> }
  `,
  styles: `
    :host { display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
    .doc { display: flex; align-items: center; gap: 8px; }
    .name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QuestionnaireDocuments {
  readonly documents = input.required<readonly QuestionnaireDocumentDto[]>();
  protected readonly perms = PERMISSIONS;
  private readonly files = inject(FilesService);

  protected download(d: QuestionnaireDocumentDto): void {
    this.files.getFile({ id: d.fileId }).subscribe((body) => saveBlob(body, d.name));
  }
}
