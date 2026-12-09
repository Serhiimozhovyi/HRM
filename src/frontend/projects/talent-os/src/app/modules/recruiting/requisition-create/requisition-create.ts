import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DepartmentDto, OrgService, RecruitingService, StaffingUnitDto } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiToastService } from 'ui';
import { UahPipe } from '../../../core/format/format.pipes';
import { TranslocoService } from '@jsverse/transloco';

@Component({
  selector: 'app-requisition-create',
  imports: [ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiFormField, UiButton, UahPipe],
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
  });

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

  protected err(name: 'departmentId' | 'staffingUnitId' | 'headcount'): string {
    const c = this.form.controls[name];
    return c.touched && c.invalid ? this.i18n.translate('requisitions.form.required') : '';
  }

  protected submit(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.saving()) return;
    const { staffingUnitId, headcount, comment } = this.form.getRawValue();
    this.saving.set(true);
    this.requisitions.createRequisition({ body: { staffingUnitId, headcount, fields: comment ? { comment } : null } }).subscribe({
      next: (r) => {
        this.toast.success(this.i18n.translate('requisitions.form.created'));
        void this.router.navigate(['/recruiting/requisitions', r.id]);
      },
      error: () => this.saving.set(false),
    });
  }
}
