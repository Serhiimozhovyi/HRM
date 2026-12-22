import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe } from '@jsverse/transloco';
import { CaseCardDto, OnboardingService } from 'api';
import { UiButton, UiDialog, UiFormField, UiDateInput, UiTimeInput } from 'ui';
import { num, shortTime, trimOrNull } from '../common';
import { PersonPicker } from '../person-picker';

/**
 * Дата виходу, час, адреса, «хто зустріне». Кадровик (право керувати справою) додатково змінює кінець випробувального терміну
 * (лише до виходу), особистий email, наставника, керівника й «паперовий режим»; рекрутер веде лише дату, адресу й час
 * (бекенд це перевіряє).
 */
@Component({
  selector: 'app-case-edit-dialog',
  imports: [UiDateInput, UiTimeInput, ReactiveFormsModule, TranslocoPipe, UiDialog, UiButton, UiFormField, PersonPicker],
  template: `
    <ui-dialog [title]="'onboarding.edit.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <form id="case-edit" [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <div class="two">
          <ui-form-field #sd [label]="'onboarding.edit.startDate' | transloco"
                         [hint]="card().status === 'preboarding' ? '' : ('onboarding.edit.startLocked' | transloco)">
            <ui-date-input [inputId]="sd.controlId" formControlName="startDate" data-test="edit-start" />
          </ui-form-field>
          <ui-form-field #ft [label]="'onboarding.edit.time' | transloco">
            <ui-time-input [inputId]="ft.controlId" formControlName="firstDayTime" data-test="edit-time" />
          </ui-form-field>
        </div>
        <ui-form-field #wa [label]="'onboarding.edit.address' | transloco">
          <input [id]="wa.controlId" formControlName="workAddress" maxlength="300" data-test="edit-address" />
        </ui-form-field>
        <ui-form-field #mb [label]="'onboarding.edit.meetBy' | transloco" [hint]="'onboarding.edit.meetByHint' | transloco">
          <input [id]="mb.controlId" formControlName="meetBy" maxlength="200" data-test="edit-meet" />
        </ui-form-field>
        <ui-form-field #pe [label]="'onboarding.edit.probationEnd' | transloco"
                       [hint]="(card().status === 'preboarding' ? 'onboarding.edit.probationEndHint' : 'onboarding.edit.probationEndLocked') | transloco">
          <ui-date-input [inputId]="pe.controlId" formControlName="probationEndDate" data-test="edit-end" />
        </ui-form-field>
        @if (card().canManage) {
          <ui-form-field #em [label]="'onboarding.edit.personalEmail' | transloco" [error]="emailInvalid() ? ('onboarding.edit.personalEmailInvalid' | transloco) : ''">
            <input [id]="em.controlId" type="email" formControlName="personalEmail" maxlength="254" data-test="edit-email" />
          </ui-form-field>
          <app-person-picker [label]="'onboarding.edit.mentor' | transloco" [name]="card().mentorName ?? ''" [(userId)]="mentorUserId" />
          <app-person-picker [label]="'onboarding.edit.manager' | transloco" [name]="card().managerName ?? ''" [(userId)]="managerUserId" />
          <label class="check"><input type="checkbox" formControlName="paperMode" data-test="edit-paper" /> {{ 'onboarding.edit.paperMode' | transloco }}</label>
        }
      </form>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="submit" form="case-edit" [disabled]="busy()" data-test="edit-save">{{ 'app.save' | transloco }}</button>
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
export class CaseEditDialog implements OnInit {
  readonly card = input.required<CaseCardDto>();
  readonly saved = output<CaseCardDto>();
  readonly closed = output<void>();

  private readonly api = inject(OnboardingService);
  protected readonly busy = signal(false);
  protected readonly emailInvalid = signal(false);
  protected readonly mentorUserId = signal<string | null>(null);
  protected readonly managerUserId = signal<string | null>(null);
  protected readonly form = new FormGroup({
    startDate: new FormControl('', { nonNullable: true }),
    firstDayTime: new FormControl('', { nonNullable: true }),
    workAddress: new FormControl('', { nonNullable: true }),
    meetBy: new FormControl('', { nonNullable: true }),
    probationEndDate: new FormControl('', { nonNullable: true }),
    personalEmail: new FormControl('', { nonNullable: true, validators: [Validators.email] }),
    paperMode: new FormControl(false, { nonNullable: true }),
  });

  ngOnInit(): void {
    const c = this.card();
    this.form.patchValue({
      startDate: c.startDate ?? '', firstDayTime: shortTime(c.firstDayTime), workAddress: c.workAddress ?? '', meetBy: c.meetBy ?? '',
      probationEndDate: c.probationEndDate ?? '', personalEmail: c.personalEmail ?? '', paperMode: c.paperMode,
    });
    this.mentorUserId.set(c.mentorUserId);
    this.managerUserId.set(c.managerUserId);
    if (c.status !== 'preboarding') this.form.controls.startDate.disable();
    // Після виходу кінець ВТ змінює лише рішення керівника (продовження); до виходу — лише кадровик.
    if (c.status !== 'preboarding' || !c.canManage) this.form.controls.probationEndDate.disable();
  }

  protected submit(): void {
    if (this.busy()) return;
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.emailInvalid.set(this.form.controls.personalEmail.invalid);
      return;
    }
    this.emailInvalid.set(false);
    const c = this.card();
    const v = this.form.getRawValue();
    // Не змінене поле не передаємо (null): бекенд лишає збережене значення (зокрема продовжений рішенням кінець ВТ).
    const end = this.form.controls.probationEndDate.enabled && v.probationEndDate && v.probationEndDate !== c.probationEndDate ? v.probationEndDate : null;
    const email = c.canManage && trimOrNull(v.personalEmail) !== c.personalEmail ? trimOrNull(v.personalEmail) : null;
    this.busy.set(true);
    this.api.updateOnboardingCase({
      id: c.id,
      body: {
        version: num(c.version), startDate: v.startDate || null, firstDayTime: v.startDate && v.firstDayTime ? `${v.firstDayTime}:00` : null,
        workAddress: trimOrNull(v.workAddress), meetBy: trimOrNull(v.meetBy), probationEndDate: v.startDate ? end : null,
        mentorUserId: this.mentorUserId(), managerUserId: this.managerUserId(), paperMode: c.canManage ? v.paperMode : null,
        personalEmail: email,
      },
    }).subscribe({ next: (r) => { this.busy.set(false); this.saved.emit(r); }, error: () => this.busy.set(false) });
  }
}
