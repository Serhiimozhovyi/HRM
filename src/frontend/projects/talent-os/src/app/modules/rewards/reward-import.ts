import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { CompensationService } from 'api';
import { map } from 'rxjs';
import { FileImport, FileImportApi } from '../../core/file-import';
import { quiet } from '../hr-control/control-common';

/** Премії, страхування й пільги по людині з файлу C&B (`comp.salary.read`, область «все» чи «підприємство»). */
@Component({
  selector: 'app-reward-import',
  imports: [FileImport],
  template: `<app-file-import [api]="source" prefix="rewards.import" />`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RewardImport {
  private readonly api = inject(CompensationService);
  protected readonly source: FileImportApi = {
    send: (file, options) => this.api.importRewards({ body: { file }, ...options }, quiet()).pipe(map((r) => ({ ...r, periods: r.years.map(String) }))),
    history: () => this.api.listRewardImports({}, quiet()).pipe(map((p) => p.items.map((r) => ({ ...r, periods: r.years.map(String) })))),
    template: () => this.api.getRewardImportTemplate({}, quiet()),
    templateName: 'rewards-template.xlsx',
  };
}
