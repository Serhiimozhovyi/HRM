import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CandidateDto, RecruitingService } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';

/** «Змінити контакти»: ПІБ, email, телефони й місто кандидата. Збіг з іншою карткою відхиляє сервер (409). */
@Component({
  selector: 'app-contacts-dialog',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'candidates.contacts.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <form id="contacts-form" class="stack" [formGroup]="form" (ngSubmit)="save()" novalidate>
        <ui-form-field #fn [label]="'candidates.form.fullName' | transloco" [required]="true" [error]="err('fullName')">
          <input [id]="fn.controlId" formControlName="fullName" autocomplete="off" data-test="contacts-name" />
        </ui-form-field>
        <ui-form-field #em [label]="'candidates.form.email' | transloco" [error]="err('email')">
          <input [id]="em.controlId" formControlName="email" type="email" autocomplete="off" data-test="contacts-email" />
        </ui-form-field>
        <ui-form-field #ph [label]="'candidates.form.phones' | transloco" [hint]="'candidates.form.phonesHint' | transloco">
          <input [id]="ph.controlId" formControlName="phones" autocomplete="off" data-test="contacts-phones" />
        </ui-form-field>
        <ui-form-field #ct [label]="'candidates.form.city' | transloco">
          <input [id]="ct.controlId" formControlName="city" autocomplete="off" data-test="contacts-city" />
        </ui-form-field>
      </form>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="submit" form="contacts-form" [disabled]="busy()" data-test="contacts-save">{{ 'candidates.form.save' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.stack { display: flex; flex-direction: column; gap: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ContactsDialog implements OnInit {
  readonly candidate = input.required<CandidateDto>();
  readonly saved = output<CandidateDto>();
  readonly closed = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly i18n = inject(TranslocoService);
  protected readonly busy = signal(false);
  protected readonly form = new FormGroup({
    fullName: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    email: new FormControl('', { nonNullable: true, validators: [Validators.email] }),
    phones: new FormControl('', { nonNullable: true }),
    city: new FormControl('', { nonNullable: true }),
  });

  ngOnInit(): void {
    const c = this.candidate();
    this.form.setValue({ fullName: c.fullName, email: c.email ?? '', phones: c.phones.join(', '), city: c.city ?? '' });
  }

  protected err(name: 'fullName' | 'email'): string {
    const c = this.form.controls[name];
    if (!c.touched || c.valid) return '';
    return this.i18n.translate(c.hasError('email') ? 'candidates.form.emailInvalid' : 'app.required');
  }

  protected save(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.busy()) return;
    const v = this.form.getRawValue();
    this.busy.set(true);
    this.api.updateCandidate({
      id: this.candidate().id,
      body: {
        fullName: v.fullName.trim(), email: v.email.trim() || null, city: v.city.trim() || null,
        phones: v.phones.split(/[,;\n]/).map((p) => p.trim()).filter(Boolean),
      },
    }).subscribe({ next: (c) => { this.busy.set(false); this.saved.emit(c); }, error: () => this.busy.set(false) });
  }
}
