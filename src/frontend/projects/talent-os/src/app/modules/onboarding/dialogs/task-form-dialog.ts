import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { OnboardingService, ReferenceDto, TaskDto } from 'api';
import { UiButton, UiDialog, UiFormField, UiDateInput } from 'ui';
import { trimOrNull } from '../common';

/** Додати пункт у план новачка або змінити наявний (назва, опис, виконавець, строк). */
@Component({
  selector: 'app-task-form-dialog',
  imports: [UiDateInput, ReactiveFormsModule, TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="(task() ? 'onboarding.taskForm.editTitle' : 'onboarding.taskForm.addTitle') | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <form id="task-form" [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <ui-form-field #tt [label]="'onboarding.taskForm.title' | transloco" [required]="true" [error]="titleMissing() ? ('app.required' | transloco) : ''">
          <input [id]="tt.controlId" formControlName="title" maxlength="300" data-test="task-title" />
        </ui-form-field>
        <ui-form-field #ds [label]="'onboarding.taskForm.description' | transloco">
          <textarea [id]="ds.controlId" formControlName="description" rows="2" maxlength="2000"></textarea>
        </ui-form-field>
        @if (!task()) {
          <div class="two">
            <ui-form-field #ph [label]="'onboarding.taskForm.phase' | transloco">
              <select [id]="ph.controlId" formControlName="phase" data-test="task-phase">
                @for (p of reference().phases; track p) { <option [value]="p">{{ 'onboarding.phase.' + p | transloco }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #ct [label]="'onboarding.taskForm.category' | transloco">
              <select [id]="ct.controlId" formControlName="category">
                @for (c of reference().categories; track c) { <option [value]="c">{{ 'onboarding.category.' + c | transloco }}</option> }
              </select>
            </ui-form-field>
          </div>
        }
        <div class="two">
          <ui-form-field #ak [label]="'onboarding.taskForm.assigneeKind' | transloco">
            <select [id]="ak.controlId" formControlName="assigneeKind" data-test="task-kind">
              @for (k of reference().assigneeKinds; track k) { <option [value]="k">{{ 'onboarding.assigneeKind.' + k | transloco }}</option> }
            </select>
          </ui-form-field>
          @if (isRole()) {
            <ui-form-field #ar [label]="'onboarding.taskForm.assigneeRole' | transloco">
              <select [id]="ar.controlId" formControlName="assigneeRole" data-test="task-role">
                @for (r of reference().assigneeRoles; track r) { <option [value]="r">{{ 'onboarding.role.' + r | transloco }}</option> }
              </select>
            </ui-form-field>
          }
        </div>
        <div class="two">
          <ui-form-field #dd [label]="'onboarding.taskForm.dueDate' | transloco">
            <ui-date-input [inputId]="dd.controlId" formControlName="dueDate" data-test="task-due" />
          </ui-form-field>
          @if (!task()) {
            <ui-form-field #of [label]="'onboarding.taskForm.offsetDays' | transloco" [hint]="'onboarding.taskForm.offsetHint' | transloco">
              <input [id]="of.controlId" type="number" min="-60" max="365" formControlName="offsetDays" />
            </ui-form-field>
          }
        </div>
        @if (!task()) {
          <label class="check"><input type="checkbox" formControlName="requiresApproval" /> {{ 'onboarding.taskForm.requiresApproval' | transloco }}</label>
        }
      </form>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="submit" form="task-form" [disabled]="busy()" data-test="task-save">{{ 'app.save' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `
    form { display: flex; flex-direction: column; gap: 12px; }
    .two { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TaskFormDialog implements OnInit {
  readonly caseId = input.required<string>();
  readonly reference = input.required<ReferenceDto>();
  /** Наявний пункт — режим зміни; без нього — додавання. */
  readonly task = input<TaskDto | null>(null);

  readonly saved = output<TaskDto>();
  readonly closed = output<void>();

  private readonly api = inject(OnboardingService);
  protected readonly busy = signal(false);
  protected readonly titleMissing = signal(false);
  protected readonly form = new FormGroup({
    title: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(300)] }),
    description: new FormControl('', { nonNullable: true }),
    phase: new FormControl('preboarding', { nonNullable: true }),
    category: new FormControl('other', { nonNullable: true }),
    assigneeKind: new FormControl('role', { nonNullable: true }),
    assigneeRole: new FormControl('hr_admin', { nonNullable: true }),
    dueDate: new FormControl('', { nonNullable: true }),
    offsetDays: new FormControl<number | null>(null),
    requiresApproval: new FormControl(false, { nonNullable: true }),
  });
  private readonly kind = signal('role');
  protected readonly isRole = computed(() => this.kind() === 'role');

  constructor() {
    this.form.controls.assigneeKind.valueChanges.subscribe((k) => this.kind.set(k));
  }

  ngOnInit(): void {
    const t = this.task();
    if (!t) return;
    this.form.patchValue({
      title: t.title, description: t.description ?? '', assigneeKind: t.assigneeKind, assigneeRole: t.assigneeRole ?? 'hr_admin', dueDate: t.dueDate ?? '',
    });
    this.kind.set(t.assigneeKind);
  }

  protected submit(): void {
    const v = this.form.getRawValue();
    this.titleMissing.set(!v.title.trim());
    if (this.titleMissing() || this.busy()) return;
    this.busy.set(true);
    const common = {
      title: v.title.trim(), description: trimOrNull(v.description), assigneeKind: v.assigneeKind,
      assigneeRole: v.assigneeKind === 'role' ? v.assigneeRole : null, dueDate: v.dueDate || null,
    };
    const t = this.task();
    const call = t
      ? this.api.editOnboardingTask({ id: t.id, body: common })
      : this.api.addOnboardingTask({
        id: this.caseId(), body: { ...common, phase: v.phase, category: v.category, offsetDays: v.offsetDays, requiresApproval: v.requiresApproval },
      });
    call.subscribe({ next: (r) => { this.busy.set(false); this.saved.emit(r); }, error: () => this.busy.set(false) });
  }
}
