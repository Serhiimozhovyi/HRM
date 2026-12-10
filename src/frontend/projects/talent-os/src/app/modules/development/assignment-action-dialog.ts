import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningAdminRowDto } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { kyivToday } from '../manager/manager-common';
import { CoursePicker } from './course-picker';
import { dateOrNull, num, numberOrNull } from './development-common';
import { LearnerPicker } from './learner-picker';

export type ActionMode = 'cancel' | 'complete' | 'due' | 'record';

/**
 * Дії адміністратора над призначенням в одному діалозі: «Скасувати» (примітка), «Позначити пройденим» (ручне проходження: дата не в майбутньому, години,
 * оцінка, примітка), «Змінити дедлайн» і «Проходження без призначення» (`mode = record`: працівник і курс обираються тут). Версія (`xmin`) береться з рядка.
 */
@Component({
  selector: 'app-assignment-action-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField, CoursePicker, LearnerPicker],
  template: `
    <ui-dialog [title]="'development.action.' + mode() + '.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      @if (row(); as r) { <p class="mute" data-test="action-subject">{{ r.personName }} · {{ r.courseTitle }}</p> }
      @if (mode() === 'record') {
        <app-learner-picker [label]="'development.assign.person' | transloco" [(personId)]="personId" [error]="errors()['person'] ?? ''" />
        <app-course-picker [label]="'development.assign.course' | transloco" [(courseId)]="courseId" [error]="errors()['course'] ?? ''" />
      }
      @if (mode() === 'complete' || mode() === 'record') {
        <div class="grid">
          <ui-form-field #c [label]="'development.action.completedOn' | transloco" [required]="true" [error]="errors()['date'] ?? ''">
            <input [id]="c.controlId" type="date" [max]="today" [value]="completedOn()" (input)="completedOn.set($any($event.target).value)" data-test="action-completed-on" />
          </ui-form-field>
          <ui-form-field #h [label]="'development.action.hours' | transloco" [error]="errors()['hours'] ?? ''">
            <input [id]="h.controlId" type="text" inputmode="decimal" (input)="hours.set($any($event.target).value)" data-test="action-hours" />
          </ui-form-field>
          <ui-form-field #s [label]="'development.action.score' | transloco" [error]="errors()['score'] ?? ''">
            <input [id]="s.controlId" type="text" inputmode="decimal" (input)="score.set($any($event.target).value)" data-test="action-score" />
          </ui-form-field>
        </div>
      }
      @if (mode() === 'due') {
        <ui-form-field #d [label]="'development.action.dueOn' | transloco" [hint]="'development.action.dueHint' | transloco" [error]="errors()['due'] ?? ''">
          <input [id]="d.controlId" type="date" [value]="dueOn()" (input)="dueOn.set($any($event.target).value)" data-test="action-due-on" />
        </ui-form-field>
      }
      @if (mode() !== 'due') {
        <ui-form-field #n [label]="'development.action.note' | transloco">
          <textarea [id]="n.controlId" rows="2" maxlength="2000" (input)="note.set($any($event.target).value)" data-test="action-note"></textarea>
        </ui-form-field>
      }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="action-cancel">{{ 'app.cancel' | transloco }}</button>
        <button uiButton [variant]="mode() === 'cancel' ? 'danger' : 'primary'" type="button" [disabled]="busy()" (click)="submit()" data-test="action-confirm">
          {{ 'development.action.' + mode() + '.confirm' | transloco }}
        </button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.grid { display: grid; grid-template-columns: 1fr 1fr 1fr; gap: 12px; } input, textarea { width: 100%; } .mute { color: var(--ui-mute); margin: 0; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssignmentActionDialog implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  readonly mode = input.required<ActionMode>();
  readonly row = input<LearningAdminRowDto | null>(null);
  readonly done = output<void>();
  readonly closed = output<void>();

  protected readonly today = kyivToday();
  protected readonly personId = signal('');
  protected readonly courseId = signal('');
  protected readonly completedOn = signal(kyivToday());
  protected readonly hours = signal('');
  protected readonly score = signal('');
  protected readonly note = signal('');
  protected readonly dueOn = signal('');
  protected readonly errors = signal<Record<string, string>>({});
  protected readonly busy = signal(false);

  ngOnInit(): void { this.dueOn.set(this.row()?.dueOn ?? ''); }

  private validate(): Record<string, string> {
    const e: Record<string, string> = {};
    const req = this.i18n.translate('development.form.required');
    const mode = this.mode();
    if (mode === 'record') {
      if (!this.personId()) e['person'] = req;
      if (!this.courseId()) e['course'] = req;
    }
    if (mode === 'complete' || mode === 'record') {
      if (!this.completedOn()) e['date'] = req;
      else if (this.completedOn() > this.today) e['date'] = this.i18n.translate('development.action.dateFuture');
      const h = numberOrNull(this.hours());
      if (h !== null && (Number.isNaN(h) || h <= 0 || h > 1000)) e['hours'] = this.i18n.translate('development.action.hoursInvalid');
      const s = numberOrNull(this.score());
      if (s !== null && (Number.isNaN(s) || s < 0 || s > 100)) e['score'] = this.i18n.translate('development.action.scoreInvalid');
    }
    if (mode === 'due' && this.dueOn() && this.dueOn() < this.today) e['due'] = this.i18n.translate('development.action.dueInPast');
    return e;
  }

  protected submit(): void {
    const errors = this.validate();
    this.errors.set(errors);
    if (Object.keys(errors).length || this.busy()) return;
    const r = this.row();
    const version = r ? num(r.version) : null;
    const note = this.note().trim() || null;
    const completion = { completedOn: this.completedOn(), hours: numberOrNull(this.hours()), score: numberOrNull(this.score()), note };
    this.busy.set(true);
    const call: Observable<unknown> = this.mode() === 'cancel' ? this.api.cancelLearningAssignment({ id: r!.id, body: { note, version } })
      : this.mode() === 'complete' ? this.api.completeLearningAssignment({ id: r!.id, body: { ...completion, version } })
      : this.mode() === 'due' ? this.api.setLearningAssignmentDue({ id: r!.id, body: { dueOn: dateOrNull(this.dueOn()), version } })
      : this.api.recordLearningCompletion({ body: { ...completion, personId: this.personId(), courseId: this.courseId() } });
    call.subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate(`development.action.${this.mode()}.done`)); this.done.emit(); },
      error: () => this.busy.set(false),
    });
  }
}
