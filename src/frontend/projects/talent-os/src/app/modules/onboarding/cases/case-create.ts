import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, OnboardingService, OrgService, StaffingUnitDto } from 'api';
import { UiButton, UiFormField, UiPageHeader, UiToastService, UiDateInput } from 'ui';
import { ONBOARDING_STYLES, trimOrNull } from '../common';
import { PersonPicker } from '../person-picker';

/** Ручна справа для найму поза ATS: штатна одиниця, ПІБ, особистий email, керівник, дата виходу. */
@Component({
  selector: 'app-onboarding-case-create',
  imports: [UiDateInput, ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiFormField, UiButton, PersonPicker],
  template: `
    <ui-page-header [title]="'onboarding.create.title' | transloco" [subtitle]="'onboarding.create.subtitle' | transloco"
                    [crumbs]="'onboarding.list.title' | transloco" />
    <form class="card form" [formGroup]="form" (ngSubmit)="submit()" novalidate>
      <ui-form-field #dp [label]="'onboarding.create.department' | transloco" [required]="true" [error]="err('departmentId')">
        <select [id]="dp.controlId" formControlName="departmentId" data-test="create-department">
          <option value="">—</option>
          @for (d of departments(); track d.id) { <option [value]="d.id">{{ d.name }}</option> }
        </select>
      </ui-form-field>
      <ui-form-field #su [label]="'onboarding.create.unit' | transloco" [required]="true" [error]="err('staffingUnitId')">
        <select [id]="su.controlId" formControlName="staffingUnitId" data-test="create-unit">
          <option value="">—</option>
          @for (u of units(); track u.id) { <option [value]="u.id">{{ u.positionName }}</option> }
        </select>
      </ui-form-field>
      <ui-form-field #fn [label]="'onboarding.create.fullName' | transloco" [required]="true" [error]="err('fullName')">
        <input [id]="fn.controlId" formControlName="fullName" maxlength="200" data-test="create-name" />
      </ui-form-field>
      <ui-form-field #em [label]="'onboarding.create.personalEmail' | transloco" [hint]="'onboarding.create.personalEmailHint' | transloco"
                     [error]="err('personalEmail')">
        <input [id]="em.controlId" type="email" formControlName="personalEmail" data-test="create-email" />
      </ui-form-field>
      <app-person-picker [label]="'onboarding.create.manager' | transloco" [hint]="'onboarding.create.managerHint' | transloco"
                         [(userId)]="managerUserId" />
      <ui-form-field #sd [label]="'onboarding.create.startDate' | transloco">
        <ui-date-input [inputId]="sd.controlId" formControlName="startDate" data-test="create-start" />
      </ui-form-field>
      <div class="row">
        <button uiButton variant="primary" type="submit" [disabled]="saving()" data-test="create-submit">{{ 'onboarding.create.submit' | transloco }}</button>
        <a uiButton variant="ghost" routerLink="/onboarding">{{ 'app.cancel' | transloco }}</a>
      </div>
    </form>
  `,
  styles: `${ONBOARDING_STYLES} .form { max-width: 560px; gap: 14px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CaseCreate implements OnInit {
  private readonly api = inject(OnboardingService);
  private readonly org = inject(OrgService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly form = new FormGroup({
    departmentId: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    staffingUnitId: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    fullName: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(200)] }),
    personalEmail: new FormControl('', { nonNullable: true, validators: [Validators.email] }),
    startDate: new FormControl('', { nonNullable: true }),
  });
  protected readonly managerUserId = signal<string | null>(null);
  protected readonly departments = signal<DepartmentDto[]>([]);
  protected readonly units = signal<StaffingUnitDto[]>([]);
  protected readonly saving = signal(false);

  ngOnInit(): void {
    this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.form.controls.departmentId.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((id) => {
      this.form.controls.staffingUnitId.reset('');
      this.units.set([]);
      if (id) this.org.listStaffingUnits({ departmentId: id }).subscribe((u) => this.units.set(u));
    });
  }

  protected err(name: 'departmentId' | 'staffingUnitId' | 'fullName' | 'personalEmail'): string {
    const c = this.form.controls[name];
    if (!(c.touched && c.invalid)) return '';
    return this.i18n.translate(name === 'personalEmail' ? 'onboarding.create.emailInvalid' : 'app.required');
  }

  protected submit(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.saving()) return;
    const v = this.form.getRawValue();
    this.saving.set(true);
    this.api.createOnboardingCase({
      body: {
        staffingUnitId: v.staffingUnitId, fullName: v.fullName.trim(), personalEmail: trimOrNull(v.personalEmail),
        managerUserId: this.managerUserId(), startDate: v.startDate || null,
      },
    }).subscribe({
      next: (c) => { this.toast.success(this.i18n.translate('onboarding.create.done')); void this.router.navigate(['/onboarding', c.id]); },
      error: () => this.saving.set(false),
    });
  }
}
