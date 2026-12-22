import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService } from 'api';
import { UiButton, UiDateInput, UiDrawer, UiFormField } from 'ui';
import { DEV_STYLES, DevErrors, DevLookups, PickOption, problemOf, quiet, today } from '../team/dev-common';
import { EntityPicker } from '../team/entity-picker';

/** Дата за стільки місяців уперед (31 січня + 1 місяць = останній день лютого). */
export function addMonths(day: string, n: number): string {
  const [y, m, d] = day.split('-').map(Number);
  const last = new Date(Date.UTC(y, m + n, 0)).getUTCDate();
  return new Date(Date.UTC(y, m - 1 + n, Math.min(d, last))).toISOString().slice(0, 10);
}
export const MAX_PLAN_MONTHS = 24;
export const periodBad = (from: string, to: string): boolean => !from || !to || from > to || to > addMonths(from, MAX_PLAN_MONTHS);

/** Чернетка плану розвитку: людина, назва, період. Після створення відкривається сторінка плану, де додають цілі. */
@Component({
  selector: 'app-plan-create',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput, EntityPicker],
  template: `
    <ui-drawer [title]="'devTeam.plans.create' | transloco" [subtitle]="person()?.label ?? null" [width]="520" (closed)="closed.emit()">
      <form id="plan-create" class="form" [formGroup]="form" (ngSubmit)="save()" novalidate>
        @if (!person()) {
          <ui-form-field #p [label]="'devTeam.person.title' | transloco" [required]="true" [error]="submitted() && !chosen() ? ('devTeam.pick.needPerson' | transloco) : ''">
            <app-entity-picker [inputId]="p.controlId" [search]="lookups.people" [placeholder]="'devTeam.pick.person' | transloco" [(value)]="chosen" />
          </ui-form-field>
        }
        <ui-form-field #t [label]="'devTeam.plan.name' | transloco" [required]="true" [hint]="'devTeam.plan.visibleHint' | transloco" [error]="submitted() && !form.value.title?.trim() ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" type="text" maxlength="200" formControlName="title" data-test="plan-title" />
        </ui-form-field>
        <ui-form-field #f [label]="'devTeam.plan.from' | transloco" [required]="true"><ui-date-input [inputId]="f.controlId" formControlName="from" /></ui-form-field>
        <ui-form-field #u [label]="'devTeam.plan.to' | transloco" [required]="true" [error]="submitted() && bad() ? ('devTeam.plan.badPeriod' | transloco) : ''"><ui-date-input [inputId]="u.controlId" formControlName="to" /></ui-form-field>
        @if (error()) {
          <div role="alert" data-test="plan-error"><p class="error">{{ error() }}</p>
            @if (existing()) { <button uiButton type="button" (click)="openPlan(existing())" data-test="plan-existing">{{ 'devTeam.plan.openExisting' | transloco }}</button> }</div>
        }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="plan-create" [disabled]="busy()" data-test="plan-save">{{ 'devTeam.plan.createNext' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PlanCreate implements OnInit {
  /** Для кого план; порожньо — обрати у формі. */
  readonly person = input<PickOption | null>(null);
  /** Номінація кадрового резерву, з якої створюють план. Працівник цього зв'язку не бачить ніде. */
  readonly nominationId = input<string | null>(null);
  readonly closed = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  protected readonly lookups = inject(DevLookups);
  protected readonly form = new FormGroup({
    title: new FormControl('', { nonNullable: true, validators: [Validators.maxLength(200)] }),
    from: new FormControl(today(), { nonNullable: true }),
    to: new FormControl(addMonths(today(), 12), { nonNullable: true }),
  });
  protected readonly chosen = signal<PickOption | null>(null);
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly existing = signal('');

  ngOnInit(): void { this.form.controls.title.setValue(this.i18n.translate('devTeam.plan.defaultName')); }

  protected bad(): boolean { const v = this.form.getRawValue(); return periodBad(v.from, v.to); }
  protected openPlan(id: string): void { this.closed.emit(); void this.router.navigate(['/development/idps', id]); }

  protected save(): void {
    this.submitted.set(true);
    const personId = (this.person() ?? this.chosen())?.id;
    const v = this.form.getRawValue();
    if (!personId || !v.title.trim() || this.bad() || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.existing.set('');
    this.api.createDevelopmentPlan({ body: { personId, title: v.title.trim(), periodFrom: v.from, periodTo: v.to, nominationId: this.nominationId() } }, quiet()).subscribe({
      next: (p) => this.openPlan(p.id),
      error: (e: unknown) => {
        this.busy.set(false);
        this.error.set(this.errors.text(e));
        const p = problemOf(e);
        if (p.code === 'idp_already_open' && typeof p['idpId'] === 'string') this.existing.set(p['idpId']);
      },
    });
  }
}
