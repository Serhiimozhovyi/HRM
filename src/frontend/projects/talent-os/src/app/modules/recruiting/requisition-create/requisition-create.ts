import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DepartmentDto, OrgService, RecruitingService, StaffingUnitDto } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiToastService, UiDateInput } from 'ui';
import { UahPipe } from '../../../core/format/format.pipes';
import { TranslocoService } from '@jsverse/transloco';

export type VacancyType = 'permanent' | 'temporary' | 'maternity' | 'replacement_of_mobilized';
export const VACANCY_TYPES: VacancyType[] = ['permanent', 'temporary', 'maternity', 'replacement_of_mobilized'];

const lines = (text: string): string[] => text.split('\n').map((l) => l.trim()).filter(Boolean);

/** Поля БВ-1 для jsonb `fields`: текстові блоки (списки — рядками), тип вакансії, дата повернення, бронювання. */
export function buildFields(v: {
  comment: string; description: string; responsibilities: string; requirements: string; conditions: string;
  vacancyType: VacancyType; expectedReturnDate: string; reservationNeeded: boolean;
}): Record<string, unknown> {
  const fields: Record<string, unknown> = {
    description: v.description.trim(),
    vacancyType: v.vacancyType,
    reservationNeeded: v.reservationNeeded,
  };
  if (v.comment.trim()) fields['comment'] = v.comment.trim();
  if (lines(v.responsibilities).length) fields['responsibilities'] = lines(v.responsibilities);
  if (lines(v.requirements).length) fields['requirements'] = lines(v.requirements);
  if (v.conditions.trim()) fields['conditions'] = v.conditions.trim();
  if (v.vacancyType !== 'permanent' && v.expectedReturnDate) fields['expectedReturnDate'] = v.expectedReturnDate;
  return fields;
}

@Component({
  selector: 'app-requisition-create',
  imports: [UiDateInput, ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiFormField, UiButton, UahPipe],
  templateUrl: './requisition-create.html',
  styleUrl: './requisition-create.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequisitionCreate implements OnInit {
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
    comment: new FormControl('', { nonNullable: true }),
    description: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(4000)] }),
    responsibilities: new FormControl('', { nonNullable: true, validators: [Validators.maxLength(4000)] }),
    requirements: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(4000)] }),
    conditions: new FormControl('', { nonNullable: true, validators: [Validators.maxLength(4000)] }),
    vacancyType: new FormControl<VacancyType>('permanent', { nonNullable: true, validators: [Validators.required] }),
    expectedReturnDate: new FormControl('', { nonNullable: true }),
    reservationNeeded: new FormControl(false, { nonNullable: true }),
  });

  protected readonly vacancyTypes = VACANCY_TYPES;
  private readonly vacancyType = toSignal(this.form.controls.vacancyType.valueChanges, { initialValue: 'permanent' as VacancyType });
  /** Для тимчасової, декретної вакансії й заміщення мобілізованого очікувана дата повернення обов'язкова (БВ-1). */
  protected readonly needsReturnDate = computed(() => this.vacancyType() !== 'permanent');

  protected readonly departments = signal<DepartmentDto[]>([]);
  protected readonly units = signal<StaffingUnitDto[]>([]);
  protected readonly free = (u: StaffingUnitDto) => Number(u.rate) - Number(u.occupied);
  protected readonly saving = signal(false);

  private readonly unitId = toSignal(this.form.controls.staffingUnitId.valueChanges, { initialValue: '' });
  /** Знімок посади/окладу/керівника, який бекенд підставить у заявку (БВ-4). */
  protected readonly selectedUnit = computed(() => this.units().find((u) => u.id === this.unitId()) ?? null);

  ngOnInit(): void {
    this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.form.controls.departmentId.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((id) => {
      this.form.controls.staffingUnitId.reset('');
      this.units.set([]);
      if (id) this.org.listStaffingUnits({ departmentId: id }).subscribe((u) => this.units.set(u));
    });
  }

  protected err(name: 'departmentId' | 'staffingUnitId' | 'headcount' | 'description' | 'requirements'): string {
    const c = this.form.controls[name];
    return c.touched && c.invalid ? this.i18n.translate('requisitions.form.required') : '';
  }

  protected returnDateErr(): string {
    const c = this.form.controls.expectedReturnDate;
    return this.needsReturnDate() && c.touched && !c.value ? this.i18n.translate('requisitions.form.required') : '';
  }

  protected submit(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.saving()) return;
    const v = this.form.getRawValue();
    if (v.vacancyType !== 'permanent' && !v.expectedReturnDate) {
      this.form.controls.expectedReturnDate.markAsTouched();
      return;
    }
    this.saving.set(true);
    this.requisitions.createRequisition({ body: { staffingUnitId: v.staffingUnitId, headcount: v.headcount, fields: buildFields(v) } }).subscribe({
      next: (r) => {
        this.toast.success(this.i18n.translate('requisitions.form.created'));
        void this.router.navigate(['/recruiting/requisitions', r.id]);
      },
      error: () => this.saving.set(false),
    });
  }
}
