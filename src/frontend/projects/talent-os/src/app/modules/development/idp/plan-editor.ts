import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormArray, FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentPlanDto, DevelopmentPlanUpdateBody, DevelopmentService } from 'api';
import { UiButton, UiDateInput, UiDialog, UiDrawer, UiFormField, UiToastService } from 'ui';
import { DEV_STYLES, DevErrors, DevLookups, PickOption, quiet, today } from '../team/dev-common';
import { EntityPicker } from '../team/entity-picker';
import { periodBad } from './plan-create';

const KINDS = ['course', 'program', 'task', 'mentoring', 'project'] as const;
const text = (v = '') => new FormControl(v, { nonNullable: true });

type ActionForm = FormGroup<{
  id: FormControl<string | null>; kind: FormControl<string>; title: FormControl<string>; target: FormControl<PickOption | null>; due: FormControl<string>; dueWas: FormControl<string>;
}>;
type GoalForm = FormGroup<{ id: FormControl<string | null>; title: FormControl<string>; due: FormControl<string>; actions: FormArray<ActionForm> }>;

const actionForm = (a?: { id: string; kind: string; title: string | null; target: PickOption | null; dueOn: string | null }): ActionForm => new FormGroup({
  id: new FormControl(a?.id ?? null), kind: text(a?.kind ?? 'task'), title: text(a?.title ?? ''), target: new FormControl<PickOption | null>(a?.target ?? null),
  due: text(a?.dueOn ?? ''), dueWas: text(a?.dueOn ?? ''),
});
const goalForm = (id: string | null, title: string, due: string | null, actions: ActionForm[]): GoalForm =>
  new FormGroup({ id: new FormControl(id), title: text(title), due: text(due ?? ''), actions: new FormArray(actions) });

/** Зміст плану цілком: назва, період, цілі й дії. Вид, курс і програму наявної дії змінити не можна: її вилучають і додають нову. */
@Component({
  selector: 'app-plan-editor',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDrawer, UiDialog, UiButton, UiFormField, UiDateInput, EntityPicker],
  template: `
    <ui-drawer [title]="'devTeam.editor.title' | transloco" [subtitle]="plan().person.fullName" [width]="760" (closed)="leave()">
      <form id="plan-editor" class="form" [formGroup]="form" (ngSubmit)="save()" novalidate>
        <p class="hint">{{ 'devTeam.plan.visibleHint' | transloco }}</p>
        @if (plan().status === 'active') { <p class="hint" data-test="active-hint">{{ 'devTeam.editor.activeHint' | transloco }}</p> }
        <ui-form-field #t [label]="'devTeam.plan.name' | transloco" [required]="true" [error]="submitted() && !form.value.title?.trim() ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" type="text" maxlength="200" formControlName="title" data-test="edit-title" />
        </ui-form-field>
        <div class="two">
          <ui-form-field #f [label]="'devTeam.plan.from' | transloco" [required]="true"><ui-date-input [inputId]="f.controlId" formControlName="from" /></ui-form-field>
          <ui-form-field #u [label]="'devTeam.plan.to' | transloco" [required]="true"><ui-date-input [inputId]="u.controlId" formControlName="to" /></ui-form-field>
        </div>
        @if (submitted() && badPeriod()) { <p class="error" role="alert">{{ 'devTeam.plan.badPeriod' | transloco }}</p> }
        <div formArrayName="goals" class="form">
          @for (g of goals.controls; track g; let gi = $index) {
            <fieldset [formGroupName]="gi" data-test="edit-goal">
              <legend>{{ 'devTeam.editor.goal' | transloco: { n: gi + 1 } }}</legend>
              <div class="line">
                <ui-form-field #gt class="wide" [label]="'devTeam.editor.goalText' | transloco" [required]="true" [error]="submitted() && !g.value.title?.trim() ? ('app.required' | transloco) : ''">
                  <input [id]="gt.controlId" type="text" maxlength="500" formControlName="title" data-test="goal-title" />
                </ui-form-field>
                <ui-form-field #gd [label]="'devTeam.editor.due' | transloco"><ui-date-input [inputId]="gd.controlId" formControlName="due" /></ui-form-field>
                <button uiButton size="sm" variant="ghost" type="button" (click)="goals.removeAt(gi); form.markAsDirty()" data-test="goal-remove">{{ 'devTeam.editor.removeGoal' | transloco }}</button>
              </div>
              <div formArrayName="actions" class="form">
                @for (a of g.controls.actions.controls; track a; let ai = $index) {
                  <div class="action" [formGroupName]="ai" data-test="edit-action">
                    <div class="line">
                      <ui-form-field #k [label]="'devTeam.editor.kind' | transloco">
                        @if (a.value.id) { <span class="fixed" [id]="k.controlId">{{ 'devTeam.kind.' + a.value.kind | transloco }}</span> }
                        @else {
                          <select [id]="k.controlId" formControlName="kind" (change)="a.controls.target.setValue(null)" data-test="action-kind">
                            @for (x of kinds; track x) { <option [value]="x">{{ 'devTeam.kind.' + x | transloco }}</option> }
                          </select>
                        }
                      </ui-form-field>
                      <ui-form-field #at class="wide" [label]="(learning(a) ? 'devTeam.editor.note' : 'devTeam.editor.actionText') | transloco" [required]="!learning(a)"
                        [error]="submitted() && !learning(a) && !a.value.title?.trim() ? ('app.required' | transloco) : ''">
                        <input [id]="at.controlId" type="text" maxlength="500" formControlName="title" data-test="action-title" />
                      </ui-form-field>
                      <ui-form-field #ad [label]="'devTeam.editor.due' | transloco"><ui-date-input [inputId]="ad.controlId" formControlName="due" data-test="action-due" /></ui-form-field>
                      <button uiButton size="sm" variant="ghost" type="button" (click)="g.controls.actions.removeAt(ai); form.markAsDirty()" data-test="action-remove">{{ 'devTeam.editor.remove' | transloco }}</button>
                    </div>
                    @if (learning(a)) {
                      @if (a.value.id) { <p class="hint">{{ a.value.target?.label }}</p> }
                      @else if (a.value.kind === 'course') { <app-entity-picker [search]="lookups.courses" [min]="0" [placeholder]="'devTeam.pick.course' | transloco" [value]="a.value.target ?? null" (valueChange)="pick(a, $event)" /> }
                      @else { <app-entity-picker [search]="lookups.programs" [min]="0" [placeholder]="'devTeam.pick.program' | transloco" [value]="a.value.target ?? null" (valueChange)="pick(a, $event)" /> }
                      @if (submitted() && !a.value.id && !a.value.target) { <p class="error" role="alert">{{ 'devTeam.editor.needTarget' | transloco }}</p> }
                    }
                    @if (submitted() && badDue(a)) { <p class="error" role="alert" data-test="bad-due">{{ 'devTeam.editor.badDue' | transloco }}</p> }
                  </div>
                }
              </div>
              <button uiButton size="sm" type="button" (click)="g.controls.actions.push(newAction()); form.markAsDirty()" data-test="action-add">{{ 'devTeam.editor.addAction' | transloco }}</button>
            </fieldset>
          }
        </div>
        <div><button uiButton type="button" (click)="goals.push(newGoal()); form.markAsDirty()" data-test="goal-add">{{ 'devTeam.editor.addGoal' | transloco }}</button></div>
        @if (error()) {
          <div role="alert" data-test="edit-error"><p class="error">{{ error() }}</p>
            @if (stale()) { <button uiButton type="button" (click)="conflict.emit()" data-test="edit-reload">{{ 'devTeam.editor.reload' | transloco }}</button> }</div>
        }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="plan-editor" [disabled]="busy() || stale()" data-test="edit-save">{{ 'app.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="leave()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
    @if (leaving()) {
      <ui-dialog [title]="'devTeam.editor.leaveTitle' | transloco" (closed)="leaving.set(false)">
        <p>{{ 'devTeam.editor.leaveText' | transloco }}</p>
        <div uiDialogActions class="row">
          <button uiButton type="button" (click)="leaving.set(false)">{{ 'devTeam.editor.stay' | transloco }}</button>
          <button uiButton variant="danger" type="button" (click)="closed.emit()" data-test="edit-discard">{{ 'devTeam.editor.discard' | transloco }}</button>
        </div>
      </ui-dialog>
    }
  `,
  styles: [DEV_STYLES, `
    .two { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
    fieldset { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px; margin: 0; display: flex; flex-direction: column; gap: 12px; align-items: stretch; }
    fieldset > button { align-self: flex-start; }
    legend { font-size: 13px; font-weight: 600; padding: 0 4px; }
    .line { display: flex; gap: 8px; align-items: flex-end; }
    .line > * { width: 140px; flex: none; }
    .line > .wide { flex: 1; min-width: 0; width: auto; }
    .line > button { width: auto; }
    .action { background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 10px; display: flex; flex-direction: column; gap: 8px; }
    .fixed { font-size: 13px; line-height: 32px; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PlanEditor implements OnInit {
  readonly plan = input.required<DevelopmentPlanDto>();
  readonly closed = output<void>();
  readonly saved = output<DevelopmentPlanDto>();
  /** Показати свіжу версію плану замість незбережених змін. */
  readonly conflict = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  protected readonly lookups = inject(DevLookups);
  protected readonly kinds = KINDS;
  protected readonly goals = new FormArray<GoalForm>([]);
  protected readonly form = new FormGroup({ title: text(), from: text(), to: text(), goals: this.goals });
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly stale = signal(false);
  protected readonly leaving = signal(false);

  ngOnInit(): void {
    const p = this.plan();
    this.form.patchValue({ title: p.title, from: p.periodFrom, to: p.periodTo });
    // Вилучене лишається в історії плану й у форму не потрапляє.
    for (const g of p.goals.filter((x) => x.status !== 'dropped')) {
      this.goals.push(goalForm(g.id, g.title, g.dueOn, g.actions.filter((a) => a.status !== 'dropped').map((a) => actionForm({
        ...a, target: a.courseId ? { id: a.courseId, label: a.courseTitle ?? '' } : a.programId ? { id: a.programId, label: a.programTitle ?? '' } : null,
      }))));
    }
    if (this.goals.length === 0) this.goals.push(this.newGoal());
  }

  protected newAction(): ActionForm { return actionForm(); }
  protected newGoal(): GoalForm { return goalForm(null, '', null, [actionForm()]); }
  protected learning(a: ActionForm): boolean { return a.value.kind === 'course' || a.value.kind === 'program'; }
  protected pick(a: ActionForm, v: PickOption | null): void { a.controls.target.setValue(v); a.markAsDirty(); }
  protected badPeriod(): boolean { const v = this.form.getRawValue(); return periodBad(v.from, v.to); }

  /** Строк дії: у межах періоду, новий — не в минулому; незмінений старий строк сервер не перевіряє. */
  protected badDue(a: ActionForm): boolean {
    const { due, dueWas, id } = a.getRawValue();
    if (!due || (id && due === dueWas)) return false;
    const v = this.form.getRawValue();
    return due < v.from || due > v.to || (!id && due < today());
  }

  private invalid(): boolean {
    return !this.form.value.title?.trim() || this.badPeriod() || this.goals.controls.some((g) => !g.value.title?.trim()
      || g.controls.actions.controls.some((a) => this.badDue(a) || (this.learning(a) ? !a.value.target : !a.value.title?.trim())));
  }

  protected leave(): void {
    if (this.busy()) return;
    if (this.form.dirty) this.leaving.set(true); else this.closed.emit();
  }

  protected save(): void {
    this.submitted.set(true);
    this.error.set('');
    if (this.busy() || this.stale()) return;
    if (this.invalid()) { this.error.set(this.i18n.translate('devTeam.editor.fix')); return; }
    const v = this.form.getRawValue();
    const body: DevelopmentPlanUpdateBody = {
      title: v.title.trim(), periodFrom: v.from, periodTo: v.to, version: this.plan().version,
      goals: v.goals.map((g) => ({
        id: g.id, title: g.title.trim(), dueOn: g.due || null,
        actions: g.actions.map((a) => ({
          id: a.id, kind: a.kind, title: a.title.trim() || null, courseId: a.kind === 'course' ? a.target?.id ?? null : null,
          programId: a.kind === 'program' ? a.target?.id ?? null : null, dueOn: a.due || null,
        })),
      })),
    };
    this.busy.set(true);
    this.api.updateDevelopmentPlan({ id: this.plan().id, body }, quiet()).subscribe({
      next: (p) => { this.toast.success(this.i18n.translate('devTeam.editor.saved')); this.saved.emit(p); },
      error: (e: unknown) => { this.busy.set(false); this.error.set(this.errors.text(e)); this.stale.set(this.errors.isConflict(e)); },
    });
  }
}
