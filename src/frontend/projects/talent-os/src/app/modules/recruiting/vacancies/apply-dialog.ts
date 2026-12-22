import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { ApplicationDto, RecruitingService } from 'api';
import { UiButton, UiDialog } from 'ui';
import { CandidateSearch } from '../candidates/candidate-search';

/** «Додати кандидата на вакансію»: обрати наявного або перейти до створення нового. */
@Component({
  selector: 'app-apply-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, CandidateSearch],
  template: `
    <ui-dialog [title]="'apply.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <app-candidate-search [label]="'apply.search' | transloco" (picked)="selected.set($event)" />
      <label class="check">
        <input type="checkbox" [checked]="sendLetter()" (change)="sendLetter.set(!sendLetter())" />
        {{ 'apply.sendLetter' | transloco }}
      </label>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="createNew()" data-test="apply-new">{{ 'apply.createNew' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="!selected() || busy()" (click)="apply()" data-test="apply-confirm">
          {{ 'apply.confirm' | transloco }}
        </button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ApplyDialog {
  readonly vacancyId = input.required<string>();
  readonly applied = output<ApplicationDto>();
  readonly closed = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);

  protected readonly selected = signal<string | null>(null);
  protected readonly sendLetter = signal(true);
  protected readonly busy = signal(false);

  protected apply(): void {
    const candidateId = this.selected();
    if (!candidateId || this.busy()) return;
    this.busy.set(true);
    this.api.applyCandidate({ id: this.vacancyId(), body: { candidateId, sendLetter: this.sendLetter() } }).subscribe({
      next: (a) => { this.busy.set(false); this.applied.emit(a); },
      error: () => this.busy.set(false),
    });
  }

  protected createNew(): void {
    void this.router.navigate(['/recruiting/candidates/new'], { queryParams: { vacancyId: this.vacancyId() } });
  }
}
