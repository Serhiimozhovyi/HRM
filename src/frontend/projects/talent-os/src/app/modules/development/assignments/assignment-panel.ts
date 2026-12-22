import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningAdminRowDto, LearningAssignmentDto } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiDateInput, UiDialog, UiDrawer, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ADMIN_STYLES, errorTitle, isStale, kyivToday, quiet } from '../admin/admin-common';
import { CompletionFields, completionBody, completionProblem, newCompletion } from './completion-fields';

export const STATUS_TONE: Record<string, 'neutral' | 'accent' | 'ok' | 'bad'> = { assigned: 'accent', in_progress: 'accent', overdue: 'bad', completed: 'ok', cancelled: 'neutral' };

/** Одне призначення: стан і дії (строк, проходження, скасування). Дії є лише в незавершеного призначення. */
@Component({
  selector: 'app-assignment-panel',
  imports: [TranslocoPipe, KyivDatePipe, UiDrawer, UiButton, UiFormField, UiDateInput, UiStatusBadge, UiDialog, CompletionFields],
  template: `
    @let a = row();
    <ui-drawer [title]="a.personName" [subtitle]="a.departmentName" [width]="560" (closed)="closed.emit()">
      <dl data-test="assignment-card">
        <dt>{{ 'devAdmin.course.one' | transloco }}</dt><dd>{{ a.courseTitle }}</dd>
        <dt>{{ 'devAdmin.kind.label' | transloco }}</dt><dd>{{ 'devAdmin.kind.' + a.kind | transloco }}</dd>
        <dt>{{ 'devAdmin.status' | transloco }}</dt><dd><ui-status-badge [tone]="tone[a.displayStatus] ?? 'neutral'">{{ 'development.mine.ast.' + a.displayStatus | transloco }}</ui-status-badge></dd>
        <dt>{{ 'devAdmin.due.label' | transloco }}</dt><dd>{{ a.dueOn ? (a.dueOn | kyivDate) : ('devAdmin.due.none' | transloco) }}</dd>
        @if (a.lmsEnrolStatus !== 'not_needed') { <dt>{{ 'devAdmin.enrol.label' | transloco }}</dt><dd>{{ 'devAdmin.enrol.' + a.lmsEnrolStatus | transloco }}</dd> }
      </dl>
      @if (!a.hasAccount && open()) { <p class="warn" data-test="no-account">{{ 'devAdmin.noAccount' | transloco }}</p> }

      @if (mode() === 'due') {
        <form class="form" id="as-form" (submit)="$event.preventDefault(); saveDue()">
          <ui-form-field #d [label]="'devAdmin.due.new' | transloco" [required]="a.kind === 'mandatory'" [error]="dueProblem() ? ('devAdmin.due.' + dueProblem() | transloco) : ''">
            <ui-date-input [inputId]="d.controlId" [value]="dueOn()" [min]="today" (valueChange)="dueOn.set($event)" data-test="due-date" />
          </ui-form-field>
        </form>
      }
      @if (mode() === 'done') {
        <form class="form" id="as-form" (submit)="$event.preventDefault(); complete()"><app-completion-fields [draft]="done()" (draftChange)="done.set($event)" /></form>
      }
      @if (error()) { <p class="err" role="alert" data-test="as-error">{{ error() }}</p> }
      <div uiDrawerActions class="row">
        @if (open()) {
          @if (mode() === null) {
            <button uiButton variant="primary" type="button" (click)="start('done')" data-test="as-done">{{ 'devAdmin.done.button' | transloco }}</button>
            <button uiButton type="button" (click)="start('due')" data-test="as-due">{{ 'devAdmin.due.change' | transloco }}</button>
            <button uiButton variant="ghost" type="button" (click)="start('cancel')" data-test="as-cancel">{{ 'devAdmin.cancel.button' | transloco }}</button>
          } @else if (mode() !== 'cancel') {
            <button uiButton variant="primary" type="submit" form="as-form" [disabled]="busy()" data-test="as-save">{{ 'app.save' | transloco }}</button>
            <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="mode.set(null)">{{ 'app.back' | transloco }}</button>
          }
        }
      </div>
    </ui-drawer>
    @if (mode() === 'cancel') {
      <ui-dialog [title]="'devAdmin.cancel.title' | transloco" (closed)="mode.set(null)">
        <p>{{ 'devAdmin.cancel.text' | transloco: { course: a.courseTitle, person: a.personName } }}</p>
        <ui-form-field #n [label]="'devAdmin.note' | transloco"><textarea [id]="n.controlId" rows="2" maxlength="1000" [value]="note()" (input)="note.set($any($event.target).value)"></textarea></ui-form-field>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="mode.set(null)">{{ 'app.back' | transloco }}</button>
        <button uiDialogActions uiButton variant="danger" type="button" [disabled]="busy()" (click)="cancel()" data-test="as-cancel-yes">{{ 'devAdmin.cancel.button' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: ADMIN_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssignmentPanel {
  readonly row = input.required<LearningAdminRowDto>();
  readonly closed = output<void>();
  /** Збережено або застаріло: список треба перечитати. */
  readonly changed = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly tone = STATUS_TONE;
  protected readonly today = kyivToday();
  protected readonly mode = signal<'due' | 'done' | 'cancel' | null>(null);
  protected readonly dueOn = signal('');
  protected readonly note = signal('');
  protected readonly done = signal(newCompletion());
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly open = computed(() => this.row().status === 'assigned' || this.row().status === 'in_progress');
  protected readonly dueProblem = computed(() => (!this.dueOn() ? (this.row().kind === 'mandatory' ? 'required' : null) : this.dueOn() < this.today ? 'past' : null));

  protected start(mode: 'due' | 'done' | 'cancel'): void {
    this.error.set('');
    if (mode === 'due') this.dueOn.set(this.row().dueOn ?? '');
    this.mode.set(mode);
  }

  protected saveDue(): void {
    if (!this.dueProblem()) this.run((id, version) => this.api.setLearningAssignmentDue({ id, body: { dueOn: this.dueOn() || null, version } }, quiet()), 'devAdmin.due.saved');
  }
  protected complete(): void {
    if (!completionProblem(this.done())) this.run((id, version) => this.api.completeLearningAssignment({ id, body: { ...completionBody(this.done()), version } }, quiet()), 'devAdmin.record.done');
  }
  protected cancel(): void {
    this.run((id, version) => this.api.cancelLearningAssignment({ id, body: { note: this.note().trim() || null, version } }, quiet()), 'devAdmin.cancel.done');
  }

  private run(call: (id: string, version: number | string) => Observable<LearningAssignmentDto>, message: string): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    call(this.row().id, this.row().version).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate(message)); this.changed.emit(); },
      error: (e: unknown) => {
        this.busy.set(false);
        if (isStale(e)) { this.toast.error(this.i18n.translate('devAdmin.stale')); this.changed.emit(); return; }
        if (this.mode() === 'cancel') this.mode.set(null);
        this.error.set(errorTitle(e) ?? this.i18n.translate('devAdmin.failed'));
      },
    });
  }
}
