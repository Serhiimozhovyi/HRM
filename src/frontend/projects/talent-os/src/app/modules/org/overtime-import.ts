import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { OrgService } from 'api';
import { UiPageHeader } from 'ui';
import { FileImport, FileImportApi } from '../../core/file-import';
import { quiet } from '../hr-control/control-common';

/** Табель понаднормових (`org.import`, тогл `org.overtime`): поіменних годин екран не показує ніде. */
@Component({
  selector: 'app-overtime-import',
  imports: [RouterLink, RouterLinkActive, TranslocoPipe, UiPageHeader, FileImport],
  template: `
    <ui-page-header [title]="'orgImport.overtime.title' | transloco" [subtitle]="'orgImport.overtime.subtitle' | transloco" />
    <nav class="tabs" [attr.aria-label]="'orgImport.tabs.label' | transloco">
      <a routerLink="/org/import" routerLinkActive="on" [routerLinkActiveOptions]="{ exact: true }">{{ 'orgImport.tabs.structure' | transloco }}</a>
      <a routerLink="/org/import/absences" routerLinkActive="on">{{ 'orgImport.tabs.absences' | transloco }}</a>
      <a routerLink="/org/import/overtime" routerLinkActive="on" data-test="tab-overtime">{{ 'orgImport.tabs.overtime' | transloco }}</a>
      <a routerLink="/org/import/dimensions" routerLinkActive="on">{{ 'orgImport.tabs.dimensions' | transloco }}</a>
    </nav>
    <app-file-import [api]="source" prefix="orgImport.overtime" />
  `,
  styleUrl: './org-import.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OvertimeImport {
  private readonly api = inject(OrgService);
  protected readonly source: FileImportApi = {
    send: (file, options) => this.api.importOvertime({ body: { file }, ...options }, quiet()),
    history: () => this.api.listOvertimeImports({}, quiet()),
    template: () => this.api.getOvertimeTemplate({}, quiet()),
    templateName: 'overtime-template.xlsx',
  };
}
