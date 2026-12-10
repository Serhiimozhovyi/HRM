import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService } from 'api';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { CoursePicker } from './course-picker';
import { dateOrNull, errorCode, errorTitle, numberOrNull, quiet } from './development-common';
import { LearnerPicker } from './learner-picker';

/** «Призначити курс» одному працівнику: курс, вид, дедлайн (дата або «N днів від призначення») і примітка (шифрується на сервері). */
@Component({
  selector: 'app-assign-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField, CoursePicker, LearnerPicker],
  template: `
    <ui-dialog [title]="'development.assign.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <app-learner-picker [label]="'development.assign.person' | transloco" [(personId)]="personId" [error]="errors()['person'] ?? ''" />
      <app-course-picker [label]="'development.assign.course' | transloco" [(courseId)]="courseId" [error]="errors()['course'] ?? ''" />
      <div class="grid">
        <ui-form-field #k [label]="'development.assign.kind' | transloco">
          <select [id]="k.controlId" (change)="kind.set($any($event.target).value)" data-test="assign-kind">
            <option value="mandatory" [selected]="kind() === 'mandatory'">{{ 'development.kind.mandatory' | transloco }}</option>
            <option value="recommended" [selected]="kind() === 'recommended'">{{ 'development.kind.recommended' | transloco }}</option>
          </select>
        </ui-form-field>
        <ui-form-field #d [label]="'development.assign.dueOn' | transloco" [error]="errors()['due'] ?? ''">
          <input [id]="d.controlId" type="date" (input)="dueOn.set($any($event.target).value)" data-test="assign-due-on" />
        </ui-form-field>
        <ui-form-field #n [label]="'development.assign.dueDays' | transloco" [hint]="'development.assign.dueHint' | transloco">
          <input [id]="n.controlId" type="text" inputmode="numeric" (input)="dueDays.set($any($event.target).value)" data-test="assign-due-days" />
        </ui-form-field>
      </div>
      <ui-form-field #nt [label]="'development.assign.note' | transloco">
        <textarea [id]="nt.controlId" rows="2" maxlength="2000" (input)="note.set($any($event.target).value)" data-test="assign-note"></textarea>
      </ui-form-field>
      @if (conflict()) { <p class="error" role="alert" data-test="assign-conflict">{{ conflict() }}</p> }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="assign-cancel">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="assign-confirm">{{ 'development.assign.confirm' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.grid { display: grid; grid-template-columns: 1fr 1fr 1fr; gap: 12px; } select, input, textarea { width: 100%; } .error { color: var(--ui-bad, var(--ui-warn)); font-size: 12px; margin: 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssignDialog {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  readonly done = output<void>();
  readonly closed = output<void>();

  protected readonly personId = signal('');
  protected readonly courseId = signal('');
  protected readonly kind = signal('mandatory');
  protected readonly dueOn = signal('');
  protected readonly dueDays = signal('');
  protected readonly note = signal('');
  protected readonly errors = signal<Record<string, string>>({});
  protected readonly conflict = signal('');
  protected readonly busy = signal(false);

  protected submit(): void {
    const req = this.i18n.translate('development.form.required');
    const days = numberOrNull(this.dueDays());
    const e: Record<string, string> = {};
    if (!this.personId()) e['person'] = req;
    if (!this.courseId()) e['course'] = req;
    if (days !== null && (!Number.isInteger(days) || days < 1 || days > 730)) e['due'] = this.i18n.translate('development.assign.dueDaysInvalid');
    this.errors.set(e);
    this.conflict.set('');
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.api.createLearningAssignment({
      body: { personId: this.personId(), courseId: this.courseId(), kind: this.kind(), dueOn: dateOrNull(this.dueOn()), dueDays: this.dueOn() ? null : days, note: this.note().trim() || null },
    }, quiet()).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('development.assign.done')); this.done.emit(); },
      error: (err) => {
        this.busy.set(false);
        this.conflict.set(errorCode(err) === 'already_assigned' ? this.i18n.translate('development.assign.alreadyAssigned') : errorTitle(err) ?? this.i18n.translate('errors.generic'));
      },
    });
  }
}
