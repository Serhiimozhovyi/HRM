import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { OnboardingService, TaskDto } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';

/** Документ виконаного пункту, якого бракує: файл або позначка «паперовий оригінал у кадровій службі». */
@Component({
  selector: 'app-document-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'onboarding.document.title' | transloco: { title: title() }" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <div class="form">
        <ui-form-field #fl [label]="'onboarding.complete.file' | transloco" [hint]="'onboarding.complete.fileHint' | transloco"
                       [error]="missing() ? ('onboarding.document.choose' | transloco) : ''">
          <input [id]="fl.controlId" type="file" accept=".pdf,.doc,.docx,.jpg,.jpeg,.png" [disabled]="paper()"
                 (change)="file.set($any($event.target).files?.[0] ?? null)" data-test="document-file" />
        </ui-form-field>
        <label class="check"><input type="checkbox" [checked]="paper()" (change)="paper.set($any($event.target).checked)" data-test="document-paper" />
          {{ 'onboarding.document.paper' | transloco }}</label>
      </div>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="document-save">{{ 'app.save' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.form { display: flex; flex-direction: column; gap: 12px; } .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DocumentDialog {
  readonly taskId = input.required<string>();
  readonly title = input.required<string>();
  readonly done = output<TaskDto>();
  readonly closed = output<void>();

  private readonly api = inject(OnboardingService);
  protected readonly file = signal<File | null>(null);
  protected readonly paper = signal(false);
  protected readonly missing = signal(false);
  protected readonly busy = signal(false);

  protected submit(): void {
    const file = this.file();
    this.missing.set(!this.paper() && !file);
    if (this.missing() || this.busy()) return;
    this.busy.set(true);
    const id = this.taskId();
    const call = this.paper() ? this.api.markOnboardingPaperOriginal({ id }) : this.api.uploadOnboardingTaskFile({ id, body: { file: file! } });
    call.subscribe({ next: (t) => { this.busy.set(false); this.done.emit(t); }, error: () => this.busy.set(false) });
  }
}
