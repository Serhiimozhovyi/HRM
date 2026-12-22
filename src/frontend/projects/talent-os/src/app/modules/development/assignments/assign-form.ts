import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService } from 'api';
import { UiButton, UiDateInput, UiDrawer, UiFormField, UiToastService } from 'ui';
import { ADMIN_STYLES, AdminDirectory, PickOption, errorCode, errorTitle, kyivToday, quiet } from '../admin/admin-common';
import { AdminPick } from '../admin/admin-parts';
import { CompletionFields, completionBody, completionProblem, newCompletion } from './completion-fields';

/** Одна людина й один курс: призначити або записати навчання, яке вже пройдено поза HRM. */
@Component({
  selector: 'app-assign-form',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput, AdminPick, CompletionFields],
  template: `
    <ui-drawer [title]="t + '.title' | transloco" [subtitle]="t + '.subtitle' | transloco" [width]="560" (closed)="closed.emit()">
      <form class="form" id="assign-form" (submit)="$event.preventDefault(); save()" data-test="assign-form">
        <app-admin-pick [label]="'devAdmin.person' | transloco" [required]="true" [min]="3" [search]="dir.people" [value]="person()" [error]="missing(person())"
                        (picked)="person.set($event)" data-test="assign-person" />
        <app-admin-pick [label]="'devAdmin.course.one' | transloco" [required]="true" [search]="dir.courses" [value]="course()" [error]="missing(course())"
                        (picked)="course.set($event)" data-test="assign-course" />
        @if (mode() === 'record') {
          <app-completion-fields [draft]="done()" (draftChange)="done.set($event)" />
        } @else {
          <ui-form-field #k [label]="'devAdmin.kind.label' | transloco">
            <select [id]="k.controlId" (change)="kind.set($any($event.target).value)" data-test="assign-kind">
              @for (x of ['mandatory', 'recommended']; track x) { <option [value]="x" [selected]="x === kind()">{{ 'devAdmin.kind.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #d [label]="'devAdmin.due.label' | transloco" [hint]="'devAdmin.due.hint' | transloco" [error]="duePast() ? ('devAdmin.due.past' | transloco) : ''">
            <ui-date-input [inputId]="d.controlId" [value]="dueOn()" [min]="today" (valueChange)="dueOn.set($event)" data-test="assign-due" />
          </ui-form-field>
          <ui-form-field #n [label]="'devAdmin.note' | transloco">
            <textarea [id]="n.controlId" rows="2" maxlength="1000" [value]="note()" (input)="note.set($any($event.target).value)"></textarea>
          </ui-form-field>
        }
        @if (error()) { <p class="err" role="alert" data-test="assign-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="assign-form" [disabled]="saving()" data-test="assign-save">{{ t + '.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: ADMIN_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssignForm {
  readonly mode = input.required<'assign' | 'record'>();
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly dir = inject(AdminDirectory);
  protected readonly today = kyivToday();
  protected readonly person = signal<PickOption | null>(null);
  protected readonly course = signal<PickOption | null>(null);
  protected readonly kind = signal('mandatory');
  protected readonly dueOn = signal('');
  protected readonly note = signal('');
  protected readonly done = signal(newCompletion());
  protected readonly saving = signal(false);
  protected readonly submitted = signal(false);
  protected readonly error = signal('');
  protected readonly duePast = computed(() => !!this.dueOn() && this.dueOn() < this.today);

  protected get t(): string { return this.mode() === 'record' ? 'devAdmin.record' : 'devAdmin.assign'; }
  protected missing(v: PickOption | null): string { return this.submitted() && !v ? this.i18n.translate('app.required') : ''; }

  protected save(): void {
    this.submitted.set(true);
    const person = this.person(), course = this.course(), record = this.mode() === 'record';
    if (this.saving() || !person || !course || (record ? completionProblem(this.done()) !== null : this.duePast())) return;
    this.saving.set(true);
    this.error.set('');
    const ids = { personId: person.id, courseId: course.id };
    const ok = { next: () => { this.saving.set(false); this.toast.success(this.i18n.translate(`${this.t}.done`)); this.saved.emit(); }, error: (e: unknown) => this.fail(e) };
    if (record) this.api.recordLearningCompletion({ body: { ...ids, ...completionBody(this.done()) } }, quiet()).subscribe(ok);
    else this.api.createLearningAssignment({ body: { ...ids, kind: this.kind(), dueOn: this.dueOn() || null, dueDays: null, note: this.note().trim() || null } }, quiet()).subscribe(ok);
  }

  private fail(e: unknown): void {
    this.saving.set(false);
    this.error.set(errorCode(e) === 'already_assigned' ? this.i18n.translate('devAdmin.assign.already') : errorTitle(e) ?? this.i18n.translate('devAdmin.failed'));
  }
}
