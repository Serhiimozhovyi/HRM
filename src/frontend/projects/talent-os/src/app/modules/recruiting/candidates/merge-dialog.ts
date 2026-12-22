import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { CandidateDto, RecruitingService } from 'api';
import { UiButton, UiDialog } from 'ui';
import { CandidateSearch } from './candidate-search';

/** «Об'єднати з…»: обрати дублікат, який буде злито в поточного кандидата. */
@Component({
  selector: 'app-merge-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, CandidateSearch],
  template: `
    <ui-dialog [title]="'merge.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <p class="ui-mute">{{ 'merge.text' | transloco: { name: targetName() } }}</p>
      <app-candidate-search [label]="'merge.search' | transloco" [exclude]="targetId()" (picked)="selected.set($event)" />
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="danger" type="button" [disabled]="!selected() || busy()" (click)="merge()" data-test="merge-confirm">
          {{ 'merge.confirm' | transloco }}
        </button>
      </ng-container>
    </ui-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MergeDialog {
  readonly targetId = input.required<string>();
  readonly targetName = input.required<string>();
  readonly merged = output<CandidateDto>();
  readonly closed = output<void>();

  private readonly api = inject(RecruitingService);
  protected readonly selected = signal<string | null>(null);
  protected readonly busy = signal(false);

  protected merge(): void {
    const sourceId = this.selected();
    if (!sourceId || this.busy()) return;
    this.busy.set(true);
    this.api.mergeCandidates({ id: this.targetId(), body: { sourceId } }).subscribe({
      next: (c) => { this.busy.set(false); this.merged.emit(c); },
      error: () => this.busy.set(false),
    });
  }
}
