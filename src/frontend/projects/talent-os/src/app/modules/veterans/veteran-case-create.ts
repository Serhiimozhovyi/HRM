import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranCoordinatorDto, VeteranPersonOptionDto, VeteransService } from 'api';
import { UiButton, UiDateInput, UiDrawer, UiFormField, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from '../hr-control/control-common';
import { kyivToday } from '../manager/manager-common';
import { VETERAN_CATEGORIES } from './veteran-actions';
import { Attempt, CONTACTS, DESK_STYLES, OPEN_STAGES, deskCode, deskError } from './veterans-desk';

const text = (v = '') => new FormControl(v, { nonNullable: true });
const need = (v = '') => new FormControl(v, { nonNullable: true, validators: [Validators.required] });

/** Нова справа: знайти людину (ім'я йде лише в тілі запиту, кожен пошук записується в журнал доступу) → згода, категорія, контакт. */
@Component({
  selector: 'app-veteran-case-create',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput],
  template: `
    <ui-drawer [title]="'veteransDesk.create.title' | transloco" [subtitle]="'veteransDesk.create.subtitle' | transloco" (closed)="closed.emit()">
      <form class="form" (submit)="$event.preventDefault(); search()">
        <ui-form-field #q [label]="'veteransDesk.create.person' | transloco" [required]="true" [hint]="'veteransDesk.create.personHint' | transloco" [error]="searchError()">
          <input [id]="q.controlId" type="text" autocomplete="off" maxlength="200" [value]="name()" (input)="name.set($any($event.target).value)" data-test="person-q" />
        </ui-form-field>
        <div class="row"><button uiButton type="submit" [disabled]="searching()" data-test="person-find">{{ 'veteransDesk.create.find' | transloco }}</button></div>
      </form>
      @if (found(); as list) {
        <fieldset class="people">
          <legend class="ui-sr-only">{{ 'veteransDesk.create.found' | transloco }}</legend>
          @for (p of list; track p.personId) {
            <label class="check"><input type="radio" name="veteran-person" [checked]="person()?.personId === p.personId" [disabled]="p.hasActiveCase" (change)="person.set(p)" data-test="person-option" />
              <span><strong>{{ p.fullName }}</strong> <span class="ui-mute">{{ about(p) }}@if (p.hasActiveCase) { · {{ 'veteransDesk.create.hasCase' | transloco }} }</span></span></label>
          } @empty { <p class="ui-mute" data-test="person-none">{{ 'veteransDesk.create.nobody' | transloco }}</p> }
        </fieldset>
      }
      <form class="form" [formGroup]="form" (ngSubmit)="save()" id="veteran-case-form" novalidate>
        <ui-form-field #cn [label]="'veterans.work.consentOn' | transloco" [required]="true" [hint]="'veterans.work.consentHint' | transloco"
          [error]="submitted() && form.controls.consent.invalid ? ('app.required' | transloco) : ''">
          <ui-date-input [inputId]="cn.controlId" formControlName="consent" [max]="today" data-test="create-consent" />
        </ui-form-field>
        <ui-form-field #ct [label]="'veterans.work.category' | transloco" [required]="true" [error]="submitted() && form.controls.category.invalid ? ('app.required' | transloco) : ''">
          <select [id]="ct.controlId" formControlName="category" data-test="create-category">
            <option value="" disabled>{{ 'veteransDesk.choose' | transloco }}</option>
            @for (c of categories; track c) { <option [value]="c">{{ 'veterans.work.categories.' + c | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #pc [label]="'veteransDesk.fields.preferredContact' | transloco" [required]="true">
          <select [id]="pc.controlId" formControlName="contact">@for (c of contacts; track c) { <option [value]="c">{{ 'veteransDesk.contacts.' + c | transloco }}</option> }</select>
        </ui-form-field>
        <ui-form-field #st [label]="'veterans.work.stage' | transloco">
          <select [id]="st.controlId" formControlName="stage">@for (s of stages; track s) { <option [value]="s">{{ 'veterans.work.stages.' + s | transloco }}</option> }</select>
        </ui-form-field>
        @if (coordinators().length) {
          <ui-form-field #co [label]="'veterans.work.coordinator' | transloco">
            <select [id]="co.controlId" formControlName="coordinator" data-test="create-coordinator">
              <option value="">{{ 'veteransDesk.create.me' | transloco }}</option>
              @for (c of coordinators(); track c.userId) { <option [value]="c.userId">{{ c.name }}</option> }
            </select>
          </ui-form-field>
        }
        <ui-form-field #mt [label]="'veteransDesk.fields.nextMeetingOn' | transloco">
          <ui-date-input [inputId]="mt.controlId" formControlName="meeting" [min]="today" />
        </ui-form-field>
        <label class="check"><input type="checkbox" formControlName="subscribe" />{{ 'veteransDesk.fields.subscribe' | transloco }}</label>
        <ui-form-field #em [label]="'veteransDesk.fields.deliveryEmail' | transloco" [hint]="'veteransDesk.fields.deliveryEmailHint' | transloco"
          [error]="submitted() && form.controls.email.invalid ? ('veteransDesk.fields.badEmail' | transloco) : ''">
          <input [id]="em.controlId" type="email" autocomplete="off" maxlength="254" formControlName="email" />
        </ui-form-field>
        @if (error()) { <p class="err" role="alert" data-test="create-error">{{ error() }}
          @if (existing(); as id) { <button uiButton size="sm" type="button" (click)="openCase.emit(id)" data-test="create-existing">{{ 'veteransDesk.create.openExisting' | transloco }}</button> }</p> }
      </form>
      <button uiDrawerActions uiButton variant="primary" type="submit" form="veteran-case-form" [disabled]="saving()" data-test="create-save">{{ 'veteransDesk.create.save' | transloco }}</button>
      <button uiDrawerActions uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
    </ui-drawer>
  `,
  styles: `${DESK_STYLES} .people { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 10px 12px; margin: 0; display: flex; flex-direction: column; gap: 8px; max-height: 240px; overflow: auto; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranCaseCreate implements OnInit {
  readonly closed = output<void>();
  /** Справу створено або вона вже є: відкрити її сторінку. */
  readonly openCase = output<string>();
  private readonly api = inject(VeteransService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly attempt = new Attempt();

  protected readonly categories = VETERAN_CATEGORIES;
  protected readonly contacts = CONTACTS;
  protected readonly stages = OPEN_STAGES;
  protected readonly today = kyivToday();
  protected readonly name = signal('');
  protected readonly searching = signal(false);
  protected readonly searchError = signal('');
  protected readonly found = signal<VeteranPersonOptionDto[] | null>(null);
  protected readonly person = signal<VeteranPersonOptionDto | null>(null);
  protected readonly coordinators = signal<VeteranCoordinatorDto[]>([]);
  protected readonly submitted = signal(false);
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly existing = signal<string | null>(null);
  protected readonly form = new FormGroup({
    consent: need(), category: need(), contact: need('in_person'), stage: need('intake'), coordinator: text(), meeting: text(),
    subscribe: new FormControl(false, { nonNullable: true }), email: new FormControl('', { nonNullable: true, validators: [Validators.email] }),
  });

  ngOnInit(): void {
    // Іншого координатора призначає лише той, хто має право передавати справи.
    if (this.auth.hasPermission(PERMISSIONS.veteransCaseAssign)) this.api.listVeteranCoordinators({}, quiet()).subscribe({ next: (l) => this.coordinators.set(l), error: () => undefined });
  }

  protected about(p: VeteranPersonOptionDto): string { return [p.positionName, p.departmentName].filter(Boolean).join(' · '); }

  protected search(): void {
    const q = this.name().trim();
    if (this.searching()) return;
    if (q.length < 3) { this.searchError.set(this.i18n.translate('veteransDesk.create.tooShort')); return; }
    this.searchError.set('');
    this.searching.set(true);
    this.person.set(null);
    this.api.searchVeteranPeople({ body: { q } }, quiet()).subscribe({
      next: (l) => { this.searching.set(false); this.found.set(l); },
      error: (e: unknown) => { this.searching.set(false); this.found.set(null); this.searchError.set(deskError(this.i18n, e)); },
    });
  }

  protected save(): void {
    this.submitted.set(true);
    this.existing.set(null);
    const p = this.person();
    if (this.saving()) return;
    if (!p) { this.error.set(this.i18n.translate('veteransDesk.create.needPerson')); return; }
    if (this.form.invalid) { this.error.set(this.i18n.translate('veteransDesk.checkFields')); return; }
    const v = this.form.getRawValue();
    const body = {
      personId: p.personId, consentGivenOn: v.consent, category: v.category, preferredContact: v.contact, stage: v.stage, coordinatorUserId: v.coordinator || null,
      nextMeetingOn: v.meeting || null, subscribePosts: v.subscribe, deliveryEmail: v.email.trim() || null,
    };
    this.error.set('');
    this.saving.set(true);
    this.api.createVeteranCase({ 'Idempotency-Key': this.attempt.keyFor(body), body }, quiet()).subscribe({
      next: (c) => { this.toast.success(this.i18n.translate('veteransDesk.create.done')); this.openCase.emit(c.id); },
      error: (e: unknown) => {
        this.saving.set(false);
        this.error.set(deskError(this.i18n, e));
        if (deskCode(e) === 'veteran_case_exists') this.existing.set(((e as HttpErrorResponse).error as { existingCaseId?: string }).existingCaseId ?? null);
      },
    });
  }
}
