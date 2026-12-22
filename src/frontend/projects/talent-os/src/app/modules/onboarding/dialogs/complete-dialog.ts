import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OnboardingService, TaskDto } from 'api';
import { switchMap } from 'rxjs';
import { UiButton, UiDialog, UiFormField } from 'ui';
import { trimOrNull } from '../common';

const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

/**
 * «Виконано» для задачі: коментар, файл (необов'язково), для задачі «обліковий запис» — обов'язковий робочий email.
 * Файл спершу прикріплюється до задачі, потім задача закривається з його id.
 */
@Component({
  selector: 'app-complete-dialog',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'onboarding.complete.title' | transloco: { title: title() }" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <form id="complete-form" [formGroup]="form" (ngSubmit)="submit()" novalidate>
        @if (category() === 'account') {
          <ui-form-field #we [label]="'onboarding.complete.workEmail' | transloco" [required]="true" [hint]="'onboarding.complete.workEmailHint' | transloco"
                         [error]="emailError()">
            <input [id]="we.controlId" type="email" formControlName="workEmail" data-test="work-email" />
          </ui-form-field>
        }
        <ui-form-field #cm [label]="'onboarding.complete.comment' | transloco">
          <textarea [id]="cm.controlId" formControlName="comment" rows="3" maxlength="2000" data-test="complete-comment"></textarea>
        </ui-form-field>
        <ui-form-field #fl [label]="'onboarding.complete.file' | transloco" [hint]="(documentRequired() ? 'onboarding.document.hint' : 'onboarding.complete.fileHint') | transloco">
          <input [id]="fl.controlId" type="file" accept=".pdf,.doc,.docx,.jpg,.jpeg,.png" (change)="file.set($any($event.target).files?.[0] ?? null)" data-test="complete-file" />
        </ui-form-field>
        @if (documentRequired() && !ownCase()) {
          <label class="check"><input type="checkbox" [checked]="paper()" (change)="paper.set($any($event.target).checked)" data-test="complete-paper" />
            {{ 'onboarding.document.paper' | transloco }}</label>
        }
      </form>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="submit" form="complete-form" [disabled]="busy()" data-test="complete-confirm">{{ 'onboarding.complete.confirm' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `form { display: flex; flex-direction: column; gap: 12px; } .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CompleteDialog {
  readonly taskId = input.required<string>();
  readonly title = input.required<string>();
  readonly category = input('other');
  readonly workEmail = input<string | null>(null);
  /** Документ особової справи: без файлу й паперового оригіналу пункт закриється, але справа потрапить у «Контроль справ». */
  readonly documentRequired = input<boolean | undefined>(false);
  /** Власна справа (новачок, звільнений): паперовий оригінал засвідчує кадрова служба, а не сам працівник. */
  readonly ownCase = input(false);

  readonly done = output<TaskDto>();
  readonly closed = output<void>();

  private readonly api = inject(OnboardingService);
  private readonly i18n = inject(TranslocoService);
  protected readonly busy = signal(false);
  protected readonly file = signal<File | null>(null);
  protected readonly paper = signal(false);
  protected readonly form = new FormGroup({
    comment: new FormControl('', { nonNullable: true, validators: [Validators.maxLength(2000)] }),
    workEmail: new FormControl('', { nonNullable: true }),
  });
  private readonly submitted = signal(false);

  protected emailError(): string {
    if (!this.submitted()) return '';
    const v = this.form.controls.workEmail.value.trim();
    return !v ? this.i18n.translate('app.required') : !EMAIL.test(v) ? this.i18n.translate('onboarding.complete.workEmailInvalid') : '';
  }

  protected submit(): void {
    this.submitted.set(true);
    const needsEmail = this.category() === 'account';
    const email = this.form.controls.workEmail.value.trim();
    if (needsEmail && (!email || !EMAIL.test(email)) || this.busy()) return;
    this.busy.set(true);
    const id = this.taskId();
    const f = this.file();
    const complete = (fileId: string | null) => this.api.completeOnboardingTask({
      id, body: { comment: trimOrNull(this.form.controls.comment.value), fileId, workEmail: needsEmail ? email : null,
        ...(this.documentRequired() && this.paper() ? { paperOriginal: true } : {}) },
    });
    const call = f
      ? this.api.uploadOnboardingTaskFile({ id, body: { file: f } }).pipe(switchMap((t) => complete(t.fileId ?? null)))
      : complete(null);
    call.subscribe({ next: (t) => { this.busy.set(false); this.done.emit(t); }, error: () => this.busy.set(false) });
  }
}
