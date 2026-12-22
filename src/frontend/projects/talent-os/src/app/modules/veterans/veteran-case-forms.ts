import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranCaseDto, VeteranRequestDto, VeteransService } from 'api';
import { UiButton, UiDateInput, UiDialog, UiDrawer, UiFormField, UiToastService } from 'ui';
import { quiet } from '../hr-control/control-common';
import { kyivToday } from '../manager/manager-common';
import { VETERAN_CATEGORIES } from './veteran-actions';
import { Attempt, CONTACTS, DESK_STYLES, OPEN_STAGES, OUTCOMES, REQUEST_MOVES, TOPICS, deskError, isStale } from './veterans-desk';

const ctl = (v = '', required = false) => new FormControl(v, { nonNullable: true, validators: required ? [Validators.required] : [] });

/**
 * Зміна справи. Надсилаємо лише поля, які змінила людина (порівняно зі станом на відкриття), з найновішою версією:
 * після конфлікту чужі зміни інших полів не затираються, а введене лишається у формі.
 */
@Component({
  selector: 'app-veteran-case-edit',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput],
  template: `
    <ui-drawer [title]="'veteransDesk.edit.title' | transloco" (closed)="closed.emit()">
      <form class="form" [formGroup]="form" (ngSubmit)="save()" id="veteran-edit-form" novalidate>
        <ui-form-field #ct [label]="'veterans.work.category' | transloco">
          <select [id]="ct.controlId" formControlName="category" data-test="edit-category">@for (c of categories; track c) { <option [value]="c">{{ 'veterans.work.categories.' + c | transloco }}</option> }</select>
        </ui-form-field>
        <ui-form-field #st [label]="'veterans.work.stage' | transloco">
          <select [id]="st.controlId" formControlName="stage" data-test="edit-stage">@for (s of stages; track s) { <option [value]="s">{{ 'veterans.work.stages.' + s | transloco }}</option> }</select>
        </ui-form-field>
        <ui-form-field #pc [label]="'veteransDesk.fields.preferredContact' | transloco">
          <select [id]="pc.controlId" formControlName="contact">@for (c of contacts; track c) { <option [value]="c">{{ 'veteransDesk.contacts.' + c | transloco }}</option> }</select>
        </ui-form-field>
        <ui-form-field #mt [label]="'veteransDesk.fields.nextMeetingOn' | transloco" [hint]="'veteransDesk.edit.meetingHint' | transloco">
          <ui-date-input [inputId]="mt.controlId" formControlName="meeting" data-test="edit-meeting" />
        </ui-form-field>
        <ui-form-field #cn [label]="'veterans.work.consentOn' | transloco" [required]="true" [error]="form.controls.consent.invalid ? ('app.required' | transloco) : ''">
          <ui-date-input [inputId]="cn.controlId" formControlName="consent" [max]="today" />
        </ui-form-field>
        <label class="check"><input type="checkbox" formControlName="subscribe" data-test="edit-subscribe" />{{ 'veteransDesk.fields.subscribe' | transloco }}</label>
        <ui-form-field #em [label]="'veteransDesk.edit.newEmail' | transloco" [hint]="(card().hasDeliveryEmail ? 'veteransDesk.edit.emailKept' : 'veteransDesk.fields.deliveryEmailHint') | transloco"
          [error]="form.controls.email.invalid ? ('veteransDesk.fields.badEmail' | transloco) : ''">
          <input [id]="em.controlId" type="email" autocomplete="off" maxlength="254" formControlName="email" />
        </ui-form-field>
        @if (card().hasDeliveryEmail) { <label class="check"><input type="checkbox" formControlName="dropEmail" data-test="edit-drop-email" />{{ 'veteransDesk.edit.dropEmail' | transloco }}</label> }
        @if (error()) { <p class="err" role="alert" data-test="edit-error">{{ error() }}</p> }
      </form>
      <button uiDrawerActions uiButton variant="primary" type="submit" form="veteran-edit-form" [disabled]="saving()" data-test="edit-save">{{ 'app.save' | transloco }}</button>
      <button uiDrawerActions uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
    </ui-drawer>
  `,
  styles: DESK_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranCaseEdit implements OnInit {
  readonly card = input.required<VeteranCaseDto>();
  readonly closed = output<void>();
  readonly saved = output<VeteranCaseDto>();
  /** Справу змінив хтось інший: сторінка перечитує її, форма лишається. */
  readonly stale = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly categories = VETERAN_CATEGORIES;
  protected readonly stages = OPEN_STAGES;
  protected readonly contacts = CONTACTS;
  protected readonly today = kyivToday();
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly form = new FormGroup({
    category: ctl(), stage: ctl(), contact: ctl(), meeting: ctl(), consent: ctl('', true), subscribe: new FormControl(false, { nonNullable: true }),
    email: new FormControl('', { nonNullable: true, validators: [Validators.email] }), dropEmail: new FormControl(false, { nonNullable: true }),
  });
  private base = this.form.getRawValue();

  ngOnInit(): void {
    const c = this.card();
    this.base = { category: c.category, stage: c.stage, contact: c.preferredContact, meeting: c.nextMeetingOn ?? '', consent: c.consentGivenOn, subscribe: c.subscribePosts, email: '', dropEmail: false };
    this.form.setValue(this.base);
  }

  protected save(): void {
    if (this.saving() || this.form.invalid) return;
    const v = this.form.getRawValue();
    const b = this.base;
    const changed = <T>(now: T, was: T): T | null => (now === was ? null : now);
    const email = v.email.trim();
    const body = {
      version: this.card().version, category: changed(v.category, b.category), stage: changed(v.stage, b.stage), preferredContact: changed(v.contact, b.contact),
      nextMeetingOn: v.meeting ? changed(v.meeting, b.meeting) : null, consentGivenOn: changed(v.consent, b.consent), subscribePosts: changed(v.subscribe, b.subscribe),
      deliveryEmail: email || (v.dropEmail ? '' : null), ...(b.meeting && !v.meeting ? { clearMeeting: true } : {}),
    };
    this.saving.set(true);
    this.error.set('');
    this.api.updateVeteranCase({ id: this.card().id, body }, quiet()).subscribe({
      next: (c) => { this.toast.success(this.i18n.translate('veteransDesk.edit.done')); this.saved.emit(c); },
      error: (e: unknown) => { this.saving.set(false); this.error.set(deskError(this.i18n, e)); if (isStale(e)) this.stale.emit(); },
    });
  }
}

/** Нове звернення чи зміна теми й назви наявного. */
@Component({
  selector: 'app-veteran-request-form',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput],
  template: `
    <ui-drawer [title]="(request() ? 'veteransDesk.request.editTitle' : 'veteransDesk.request.newTitle') | transloco" (closed)="closed.emit()">
      <form class="form" [formGroup]="form" (ngSubmit)="save()" id="veteran-request-form" novalidate>
        <ui-form-field #tp [label]="'veteransDesk.request.topic' | transloco" [required]="true" [error]="submitted() && form.controls.topic.invalid ? ('app.required' | transloco) : ''">
          <select [id]="tp.controlId" formControlName="topic" data-test="request-topic">
            <option value="" disabled>{{ 'veteransDesk.choose' | transloco }}</option>
            @for (t of topics; track t) { <option [value]="t">{{ 'veteransDesk.topics.' + t | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #tt [label]="'veteransDesk.request.name' | transloco" [required]="true" [error]="submitted() && !form.controls.title.value.trim() ? ('app.required' | transloco) : ''">
          <input [id]="tt.controlId" type="text" maxlength="120" formControlName="title" data-test="request-title" />
        </ui-form-field>
        @if (!request()) {
          <ui-form-field #na [label]="'veterans.work.nextActionText' | transloco" [hint]="'veteransDesk.request.actionHint' | transloco">
            <input [id]="na.controlId" type="text" maxlength="300" formControlName="action" data-test="request-action" />
          </ui-form-field>
          <ui-form-field #asg [label]="'veterans.work.assignee' | transloco" [hint]="'veterans.work.assigneeHint' | transloco">
            <input [id]="asg.controlId" type="text" maxlength="80" formControlName="assignee" data-test="request-assignee" />
          </ui-form-field>
          <ui-form-field #du [label]="'veterans.work.nextActionDue' | transloco"><ui-date-input [inputId]="du.controlId" formControlName="due" data-test="request-due" /></ui-form-field>
        }
        @if (error()) { <p class="err" role="alert" data-test="request-error">{{ error() }}</p> }
      </form>
      <button uiDrawerActions uiButton variant="primary" type="submit" form="veteran-request-form" [disabled]="saving()" data-test="request-save">{{ 'app.save' | transloco }}</button>
      <button uiDrawerActions uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
    </ui-drawer>
  `,
  styles: DESK_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranRequestForm implements OnInit {
  readonly caseId = input.required<string>();
  /** Звернення, яке змінюють; порожньо — нове. */
  readonly request = input<VeteranRequestDto | null>(null);
  readonly closed = output<void>();
  readonly saved = output<void>();
  readonly stale = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly attempt = new Attempt();
  protected readonly topics = TOPICS;
  protected readonly submitted = signal(false);
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly form = new FormGroup({ topic: ctl('', true), title: ctl('', true), action: ctl(), assignee: ctl(), due: ctl() });
  private base = { topic: '', title: '' };

  ngOnInit(): void {
    const r = this.request();
    if (r) { this.base = { topic: r.topic, title: r.title }; this.form.patchValue(this.base); }
  }

  protected save(): void {
    this.submitted.set(true);
    const v = this.form.getRawValue();
    const title = v.title.trim();
    if (this.saving() || this.form.invalid || !title) return;
    const action = v.action.trim(), assignee = v.assignee.trim();
    const r = this.request();
    if (!r && (action || assignee || v.due) && !(action && assignee && v.due)) { this.error.set(this.i18n.translate('veteransDesk.request.actionIncomplete')); return; }
    this.saving.set(true);
    this.error.set('');
    const body = { topic: v.topic, title, nextActionText: action || null, assigneeUserId: null, assigneeLabel: assignee || null, dueOn: v.due || null };
    const call = r
      ? this.api.updateVeteranRequest({ id: r.id, body: { version: r.version, topic: v.topic === this.base.topic ? null : v.topic, title: title === this.base.title ? null : title } }, quiet())
      : this.api.createVeteranRequest({ id: this.caseId(), 'Idempotency-Key': this.attempt.keyFor(body), body }, quiet());
    call.subscribe({
      next: () => { this.toast.success(this.i18n.translate('veteransDesk.request.done')); this.saved.emit(); },
      error: (e: unknown) => { this.saving.set(false); this.error.set(deskError(this.i18n, e)); if (isStale(e)) this.stale.emit(); },
    });
  }
}

/** Новий статус звернення; «Виконано» вимагає підсумку, а виконане чи скасоване звернення вже не змінити. */
@Component({
  selector: 'app-veteran-request-status',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'veteransDesk.status.title' | transloco: { n: request().number }" (closed)="closed.emit()">
      <ui-form-field #st [label]="'veteransDesk.status.to' | transloco" [required]="true">
        <select [id]="st.controlId" (change)="to.set($any($event.target).value)" data-test="status-to">
          <option value="" disabled [selected]="!to()">{{ 'veteransDesk.choose' | transloco }}</option>
          @for (s of moves(); track s) { <option [value]="s" [selected]="s === to()">{{ 'veteransDesk.requestStatuses.' + s | transloco }}</option> }
        </select>
      </ui-form-field>
      @if (to() === 'done') {
        <ui-form-field #oc [label]="'veteransDesk.status.outcome' | transloco" [required]="true">
          <select [id]="oc.controlId" (change)="outcome.set($any($event.target).value)" data-test="status-outcome">
            <option value="" disabled [selected]="!outcome()">{{ 'veteransDesk.choose' | transloco }}</option>
            @for (o of outcomes; track o) { <option [value]="o" [selected]="o === outcome()">{{ 'veteransDesk.outcomes.' + o | transloco }}</option> }
          </select>
        </ui-form-field>
      }
      @if (to() === 'done' || to() === 'cancelled') { <p class="ui-mute">{{ 'veteransDesk.status.final' | transloco }}</p> }
      @if (error()) { <p class="err" role="alert" data-test="status-error">{{ error() }}</p> }
      <button uiDialogActions uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      <button uiDialogActions uiButton variant="primary" type="button" [disabled]="saving() || !to() || (to() === 'done' && !outcome())" (click)="save()" data-test="status-save">{{ 'veteransDesk.status.save' | transloco }}</button>
    </ui-dialog>
  `,
  styles: DESK_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranRequestStatus {
  readonly request = input.required<VeteranRequestDto>();
  readonly closed = output<void>();
  readonly saved = output<void>();
  readonly stale = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly outcomes = OUTCOMES;
  protected readonly to = signal('');
  protected readonly outcome = signal('');
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected moves(): readonly string[] { return REQUEST_MOVES[this.request().status] ?? []; }

  protected save(): void {
    if (this.saving()) return;
    this.saving.set(true);
    this.error.set('');
    const r = this.request();
    this.api.changeVeteranRequestStatus({ id: r.id, body: { version: r.version, status: this.to(), outcome: this.to() === 'done' ? this.outcome() : null } }, quiet()).subscribe({
      next: () => { this.toast.success(this.i18n.translate('veteransDesk.status.done')); this.saved.emit(); },
      error: (e: unknown) => { this.saving.set(false); this.error.set(deskError(this.i18n, e)); if (isStale(e)) this.stale.emit(); },
    });
  }
}
