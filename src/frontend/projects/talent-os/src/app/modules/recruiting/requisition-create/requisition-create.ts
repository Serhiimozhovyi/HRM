import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, OrgService, RecruitingService, RequisitionDto, RequisitionTemplateDto, StaffingUnitDto } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiToastService } from 'ui';
import { UahPipe } from '../../../core/format/format.pipes';
import { RequisitionContentForm, buildFields, contentForm, fillContent, readFields, returnDateMissing } from '../requisition-content/requisition-content';

/** Нова заявка або правка чернетки (`:id/edit`): під час правки штатну одиницю не міняють, зберігається нова версія. */
@Component({
  selector: 'app-requisition-create',
  imports: [RequisitionContentForm, ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiFormField, UiButton, UahPipe],
  templateUrl: './requisition-create.html',
  styleUrl: './requisition-create.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequisitionCreate implements OnInit {
  /** Параметр маршруту `:id/edit`; порожній — нова заявка. */
  readonly id = input<string>();

  private readonly org = inject(OrgService);
  private readonly requisitions = inject(RecruitingService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly form = new FormGroup({
    departmentId: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    staffingUnitId: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    headcount: new FormControl(1, { nonNullable: true, validators: [Validators.required, Validators.min(1), Validators.max(100)] }),
  });

  protected readonly content = contentForm(true);
  protected readonly editing = signal<RequisitionDto | null>(null);
  protected readonly templates = signal<RequisitionTemplateDto[]>([]);

  protected readonly departments = signal<DepartmentDto[]>([]);
  protected readonly units = signal<StaffingUnitDto[]>([]);
  protected readonly free = (u: StaffingUnitDto) => Number(u.rate) - Number(u.occupied);
  protected readonly saving = signal(false);

  private readonly unitId = toSignal(this.form.controls.staffingUnitId.valueChanges, { initialValue: '' });
  /** Знімок посади/окладу/керівника, який бекенд підставить у заявку (БВ-4). */
  protected readonly selectedUnit = computed(() => this.units().find((u) => u.id === this.unitId()) ?? null);

  ngOnInit(): void {
    this.requisitions.listRequisitionTemplates().subscribe((t) => this.templates.set(t));
    const id = this.id();
    if (id) {
      this.form.controls.departmentId.disable();
      this.form.controls.staffingUnitId.disable();
      this.requisitions.getRequisition({ id }).subscribe((r) => {
        fillContent(this.content, readFields(r.fields));
        this.form.controls.headcount.setValue(Number(r.headcount));
        this.editing.set(r);
      });
      return;
    }
    this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.form.controls.departmentId.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((departmentId) => {
      this.form.controls.staffingUnitId.reset('');
      this.units.set([]);
      if (departmentId) this.org.listStaffingUnits({ departmentId }).subscribe((u) => this.units.set(u));
    });
  }

  /** Шаблон заповнює зміст; коментар і дату повернення, вже введені автором, не стирає. */
  protected applyTemplate(id: string): void {
    const template = this.templates().find((t) => t.id === id);
    if (!template) return;
    const next = readFields(template.fields);
    const now = this.content.getRawValue();
    fillContent(this.content, { ...next, comment: next.comment || now.comment, expectedReturnDate: now.expectedReturnDate });
  }

  protected err(name: 'departmentId' | 'staffingUnitId' | 'headcount'): string {
    const c = this.form.controls[name];
    return c.touched && c.invalid ? this.i18n.translate('requisitions.form.required') : '';
  }

  protected submit(): void {
    this.form.markAllAsTouched();
    this.content.markAllAsTouched();
    if (this.form.invalid || this.content.invalid || returnDateMissing(this.content) || this.saving()) return;
    const { staffingUnitId, headcount } = this.form.getRawValue();
    const content = this.content.getRawValue();
    const draft = this.editing();
    if (this.id() && !draft) return;
    this.saving.set(true);
    const call = draft
      ? this.requisitions.editRequisition({ id: draft.id, body: { version: Number(draft.version), headcount, fields: buildFields(content, draft.fields) } })
      : this.requisitions.createRequisition({ body: { staffingUnitId, headcount, fields: buildFields(content) } });
    call.subscribe({
      next: (r) => {
        this.toast.success(this.i18n.translate(draft ? 'requisitions.form.saved' : 'requisitions.form.created'));
        void this.router.navigate(['/recruiting/requisitions', r.id]);
      },
      error: () => this.saving.set(false),
    });
  }
}
