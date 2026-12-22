import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { EngagementDepartmentDto, EngagementService, ManagerCabinetService, PlanActionDto } from 'api';
import { map } from 'rxjs';
import { UiButton, UiDateInput, UiDialog, UiDrawer, UiFormField, UiToastService } from 'ui';
import { EntityPicker } from '../development/team/entity-picker';
import { FORM_STYLES, problemText, quiet } from './engagement-common';

export const PLAN_STATUSES = ['planned', 'in_progress', 'done', 'cancelled'] as const;

/** Захід плану підвищення залученості: що зробити, хто відповідає, до якого дня і в якому стані. */
@Component({
  selector: 'app-action-form',
  imports: [TranslocoPipe, UiDrawer, UiDialog, UiButton, UiFormField, UiDateInput, EntityPicker],
  template: `
    <ui-drawer [title]="(action() ? 'engagement.plan.edit' : 'engagement.plan.create') | transloco" [width]="520" (closed)="closed.emit()">
      <form id="action-form" class="form" (submit)="$event.preventDefault(); save()">
        <ui-form-field #t [label]="'engagement.plan.title' | transloco" [required]="true" [error]="submitted() && !title().trim() ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" maxlength="300" [value]="title()" (input)="title.set($any($event.target).value)" data-test="action-title" />
        </ui-form-field>
        <ui-form-field #d [label]="'engagement.department' | transloco" [required]="true" [error]="submitted() && !department() ? ('app.required' | transloco) : ''">
          <select [id]="d.controlId" [disabled]="!!action()" (change)="department.set($any($event.target).value)" data-test="action-department">
            <option value="">{{ 'engagement.choose' | transloco }}</option>
            @for (x of departments(); track x.id) { <option [value]="x.id" [selected]="x.id === department()">{{ x.name }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #o [label]="'engagement.plan.owner' | transloco">
          <app-entity-picker [inputId]="o.controlId" [search]="people" [placeholder]="'engagement.plan.ownerHint' | transloco" [(value)]="owner" />
        </ui-form-field>
        <div class="two">
          <ui-form-field #u [label]="'engagement.plan.dueOn' | transloco" [required]="true" [error]="submitted() && !dueOn() ? ('app.required' | transloco) : ''">
            <ui-date-input [inputId]="u.controlId" [value]="dueOn()" (valueChange)="dueOn.set($event)" data-test="action-due" />
          </ui-form-field>
          <ui-form-field #s [label]="'engagement.plan.status' | transloco">
            <select [id]="s.controlId" (change)="status.set($any($event.target).value)" data-test="action-status">
              @for (x of statuses; track x) { <option [value]="x" [selected]="x === status()">{{ 'engagement.plan.st.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
        </div>
        <ui-form-field #n [label]="'engagement.plan.details' | transloco">
          <textarea [id]="n.controlId" rows="4" maxlength="2000" [value]="details()" (input)="details.set($any($event.target).value)"></textarea>
        </ui-form-field>
        @if (error()) { <p class="error" role="alert" data-test="action-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="action-form" [disabled]="busy()" data-test="action-save">{{ 'app.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        @if (action()) { <button uiButton variant="ghost" type="button" (click)="removing.set(true)" data-test="action-delete">{{ 'engagement.delete' | transloco }}</button> }
      </div>
    </ui-drawer>
    @if (removing()) {
      <ui-dialog [title]="'engagement.plan.deleteTitle' | transloco" (closed)="removing.set(false)">
        <p>{{ 'engagement.plan.deleteText' | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="removing.set(false)">{{ 'app.back' | transloco }}</button>
        <button uiDialogActions uiButton variant="danger" type="button" [disabled]="busy()" (click)="remove()" data-test="action-delete-yes">{{ 'engagement.delete' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: FORM_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ActionForm implements OnInit {
  readonly action = input<PlanActionDto | null>(null);
  readonly departments = input.required<readonly EngagementDepartmentDto[]>();
  /** Підрозділ, обраний у шапці кабінету. */
  readonly preset = input<string | null>(null);
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(EngagementService);
  private readonly cabinet = inject(ManagerCabinetService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly statuses = PLAN_STATUSES;
  protected readonly title = signal('');
  protected readonly details = signal('');
  protected readonly department = signal('');
  protected readonly owner = signal<{ id: string; label: string; hint?: string | null } | null>(null);
  protected readonly dueOn = signal('');
  protected readonly status = signal('planned');
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly removing = signal(false);
  protected readonly people = (q: string) => this.cabinet.getManagerTeam({ q, departmentId: this.preset() ?? undefined }, quiet())
    .pipe(map((t) => t.people.map((m) => ({ id: m.personId, label: m.fullName, hint: m.positionName }))));

  ngOnInit(): void {
    const a = this.action();
    if (!a) { this.department.set(this.departments().some((d) => d.id === this.preset()) ? this.preset()! : this.departments().length === 1 ? this.departments()[0].id : ''); return; }
    this.title.set(a.title); this.details.set(a.details ?? ''); this.department.set(a.departmentId); this.dueOn.set(a.dueOn); this.status.set(a.status);
    if (a.ownerPersonId) this.owner.set({ id: a.ownerPersonId, label: a.ownerName ?? '—' });
  }

  protected save(): void {
    this.submitted.set(true);
    if (this.busy() || !this.title().trim() || !this.department() || !this.dueOn()) return;
    const body = {
      departmentId: this.department(), title: this.title().trim(), details: this.details().trim() || null, ownerPersonId: this.owner()?.id ?? null, dueOn: this.dueOn(), status: this.status(),
    };
    const a = this.action();
    this.busy.set(true);
    this.error.set('');
    (a ? this.api.updatePlanAction({ id: a.id, body }, quiet()) : this.api.createPlanAction({ body }, quiet())).subscribe({
      next: () => { this.toast.success(this.i18n.translate('engagement.saved')); this.saved.emit(); },
      error: (e: unknown) => { this.busy.set(false); this.error.set(problemText(this.i18n, e)); },
    });
  }

  protected remove(): void {
    const a = this.action();
    if (!a || this.busy()) return;
    this.busy.set(true);
    this.api.deletePlanAction({ id: a.id }, quiet()).subscribe({
      next: () => { this.toast.success(this.i18n.translate('engagement.deleted')); this.saved.emit(); },
      error: (e: unknown) => { this.busy.set(false); this.removing.set(false); this.error.set(problemText(this.i18n, e)); },
    });
  }
}
