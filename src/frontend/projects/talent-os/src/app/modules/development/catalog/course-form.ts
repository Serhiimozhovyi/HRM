import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, ValidatorFn, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningCourseDto } from 'api';
import { UiButton, UiDrawer, UiFormField, UiToastService } from 'ui';
import { ADMIN_STYLES, errorTitle, isStale, numOrNull, quiet } from '../admin/admin-common';

export const DIRECTIONS = ['hard', 'soft', 'safety', 'ecology', 'quality', 'other'] as const;
export const FORMATS = ['online', 'classroom', 'webinar', 'external'] as const;

const https: ValidatorFn = (c) => (!c.value || /^https:\/\//i.test(String(c.value).trim()) ? null : { https: true });
const whole: ValidatorFn = (c) => (c.value === null || Number.isInteger(Number(c.value)) ? null : { whole: true });

/** Курс каталогу: новий або зміна. У курсу з LMS сервер приймає лише напрям і строк, решта полів закрита. */
@Component({
  selector: 'app-course-form',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDrawer, UiButton, UiFormField],
  template: `
    <ui-drawer [title]="course()?.title ?? ('devAdmin.course.create' | transloco)" [subtitle]="course() ? ('devAdmin.course.edit' | transloco) : null" [width]="560" (closed)="closed.emit()">
      <form class="form" id="course-form" [formGroup]="form" (ngSubmit)="save()" novalidate data-test="course-form">
        @if (course()?.fromLms) { <p class="note" data-test="course-lms">{{ 'devAdmin.course.lmsNote' | transloco }}</p> }
        <ui-form-field #t [label]="'devAdmin.course.title' | transloco" [required]="true" [error]="bad('title') ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" maxlength="300" formControlName="title" data-test="course-title" />
        </ui-form-field>
        <ui-form-field #p [label]="'devAdmin.course.provider' | transloco">
          <input [id]="p.controlId" maxlength="200" formControlName="provider" />
        </ui-form-field>
        <div class="two">
          <ui-form-field #d [label]="'devAdmin.course.direction' | transloco">
            <select [id]="d.controlId" formControlName="direction" data-test="course-direction">
              @for (x of directions; track x) { <option [value]="x">{{ 'development.types.direction.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #f [label]="'devAdmin.course.format' | transloco">
            <select [id]="f.controlId" formControlName="format" data-test="course-format">
              @for (x of formats; track x) { <option [value]="x">{{ 'devAdmin.course.formats.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #h [label]="'devAdmin.course.hours' | transloco" [error]="bad('hours') ? ('devAdmin.course.hoursBad' | transloco) : ''">
            <input [id]="h.controlId" type="number" min="0.5" max="1000" step="0.5" formControlName="hours" />
          </ui-form-field>
          <ui-form-field #dd [label]="'devAdmin.course.dueDays' | transloco" [hint]="'devAdmin.course.dueDaysHint' | transloco" [error]="bad('defaultDueDays') ? ('devAdmin.course.dueDaysBad' | transloco) : ''">
            <input [id]="dd.controlId" type="number" min="1" max="365" formControlName="defaultDueDays" data-test="course-due" />
          </ui-form-field>
        </div>
        <ui-form-field #u [label]="'devAdmin.course.url' | transloco" [error]="bad('url') ? ('devAdmin.course.urlBad' | transloco) : ''">
          <input [id]="u.controlId" type="url" maxlength="500" placeholder="https://" formControlName="url" data-test="course-url" />
        </ui-form-field>
        <ui-form-field #ds [label]="'devAdmin.course.description' | transloco">
          <textarea [id]="ds.controlId" rows="4" maxlength="2000" formControlName="description"></textarea>
        </ui-form-field>
        @if (error()) { <p class="err" role="alert" data-test="course-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="course-form" [disabled]="saving()" data-test="course-save">{{ 'app.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: ADMIN_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CourseForm implements OnInit {
  readonly course = input<LearningCourseDto | null>(null);
  readonly closed = output<void>();
  readonly saved = output<void>();
  /** Курс змінили в іншому вікні: сторінка перечитує список. */
  readonly stale = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly directions = DIRECTIONS;
  protected readonly formats = FORMATS;
  protected readonly saving = signal(false);
  protected readonly submitted = signal(false);
  protected readonly error = signal('');

  protected readonly form = new FormGroup({
    title: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)] }),
    provider: new FormControl('', { nonNullable: true }),
    direction: new FormControl('other', { nonNullable: true }),
    format: new FormControl('online', { nonNullable: true }),
    hours: new FormControl<number | null>(null, [Validators.min(0.01), Validators.max(1000)]),
    defaultDueDays: new FormControl<number | null>(null, [Validators.min(1), Validators.max(365), whole]),
    url: new FormControl('', { nonNullable: true, validators: [https] }),
    description: new FormControl('', { nonNullable: true }),
  });

  ngOnInit(): void {
    const c = this.course();
    if (!c) return;
    this.form.setValue({
      title: c.title, provider: c.provider ?? '', direction: c.direction, format: c.format, hours: numOrNull(c.hours), defaultDueDays: numOrNull(c.defaultDueDays),
      url: c.url ?? '', description: c.description ?? '',
    });
    if (c.fromLms) for (const k of ['title', 'provider', 'format', 'hours', 'url', 'description'] as const) this.form.controls[k].disable();
  }

  protected bad(k: keyof typeof this.form.controls): boolean { return this.submitted() && this.form.controls[k].invalid; }

  protected save(): void {
    this.submitted.set(true);
    if (this.saving() || this.form.invalid) return;
    const c = this.course();
    const v = this.form.getRawValue();
    const text = (s: string) => s.trim() || null;
    const local = { direction: v.direction, defaultDueDays: numOrNull(v.defaultDueDays), version: c?.version ?? null };
    // Полів курсу з LMS не надсилаємо: порожнє значення сервер читає як «без змін».
    const body = c?.fromLms
      ? { ...local, title: null, provider: null, format: null, hours: null, url: null, description: null }
      : { ...local, title: v.title.trim(), provider: text(v.provider), format: v.format, hours: numOrNull(v.hours), url: text(v.url), description: text(v.description) };
    this.saving.set(true);
    this.error.set('');
    (c ? this.api.updateLearningCourse({ id: c.id, body }, quiet()) : this.api.createLearningCourse({ body }, quiet())).subscribe({
      next: () => { this.saving.set(false); this.toast.success(this.i18n.translate('devAdmin.course.saved')); this.saved.emit(); },
      error: (e: unknown) => {
        this.saving.set(false);
        if (isStale(e)) { this.toast.error(this.i18n.translate('devAdmin.stale')); this.stale.emit(); return; }
        this.error.set(errorTitle(e) ?? this.i18n.translate('devAdmin.failed'));
      },
    });
  }
}
