import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningCourseBody, LearningCourseDto } from 'api';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { DIRECTIONS, FORMATS, num, numberOrNull } from './development-common';

/**
 * Форма курсу HRM (створення й редагування). Курс з LMS — лише для читання: змінюються тільки напрям і строк за замовчуванням, решта полів вимкнена
 * (сервер на зміну решти відповідає 409 `course_read_only`).
 */
@Component({
  selector: 'app-course-form-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="(course() ? 'development.catalog.edit' : 'development.catalog.create') | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      @if (readOnly()) { <p class="notice" data-test="lms-readonly">{{ 'development.catalog.lmsReadOnly' | transloco }}</p> }
      <div class="form-grid">
        <ui-form-field #t class="wide" [label]="'development.catalog.fields.title' | transloco" [required]="true" [error]="errors()['title'] ?? ''">
          <input [id]="t.controlId" type="text" maxlength="300" [value]="title()" [disabled]="readOnly()" (input)="title.set($any($event.target).value)" data-test="course-title" />
        </ui-form-field>
        <ui-form-field #p [label]="'development.catalog.fields.provider' | transloco">
          <input [id]="p.controlId" type="text" maxlength="200" [value]="provider()" [disabled]="readOnly()" (input)="provider.set($any($event.target).value)" data-test="course-provider" />
        </ui-form-field>
        <ui-form-field #d [label]="'development.catalog.fields.direction' | transloco">
          <select [id]="d.controlId" (change)="direction.set($any($event.target).value)" data-test="course-direction">
            @for (o of directions; track o) { <option [value]="o" [selected]="o === direction()">{{ 'development.direction.' + o | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #f [label]="'development.catalog.fields.format' | transloco" [required]="true">
          <select [id]="f.controlId" [disabled]="readOnly()" (change)="format.set($any($event.target).value)" data-test="course-format">
            @for (o of formats; track o) { <option [value]="o" [selected]="o === format()">{{ 'development.format.' + o | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #h [label]="'development.catalog.fields.hours' | transloco" [error]="errors()['hours'] ?? ''">
          <input [id]="h.controlId" type="text" inputmode="decimal" [value]="hours()" [disabled]="readOnly()" (input)="hours.set($any($event.target).value)" data-test="course-hours" />
        </ui-form-field>
        <ui-form-field #dd [label]="'development.catalog.fields.dueDays' | transloco" [hint]="'development.catalog.dueDaysHint' | transloco" [error]="errors()['dueDays'] ?? ''">
          <input [id]="dd.controlId" type="text" inputmode="numeric" [value]="dueDays()" (input)="dueDays.set($any($event.target).value)" data-test="course-due-days" />
        </ui-form-field>
        <ui-form-field #u class="wide" [label]="'development.catalog.fields.url' | transloco" [hint]="'development.catalog.urlHint' | transloco" [error]="errors()['url'] ?? ''">
          <input [id]="u.controlId" type="url" maxlength="500" [value]="url()" [disabled]="readOnly()" (input)="url.set($any($event.target).value)" data-test="course-url" />
        </ui-form-field>
        <ui-form-field #ds class="wide" [label]="'development.catalog.fields.description' | transloco">
          <textarea [id]="ds.controlId" rows="3" maxlength="2000" [value]="description()" [disabled]="readOnly()" (input)="description.set($any($event.target).value)" data-test="course-description"></textarea>
        </ui-form-field>
      </div>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="course-cancel">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="save()" data-test="course-save">{{ 'development.catalog.save' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.form-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; } .wide { grid-column: 1 / -1; }
    input[type='text'], input[type='url'], select, textarea { width: 100%; }
    .notice { margin: 0; border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CourseFormDialog implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  readonly course = input<LearningCourseDto | null>(null);
  readonly saved = output<LearningCourseDto>();
  readonly closed = output<void>();

  protected readonly directions = DIRECTIONS;
  protected readonly formats = FORMATS;
  protected readonly title = signal('');
  protected readonly provider = signal('');
  protected readonly direction = signal<string>('other');
  protected readonly format = signal<string>('online');
  protected readonly hours = signal('');
  protected readonly dueDays = signal('');
  protected readonly url = signal('');
  protected readonly description = signal('');
  protected readonly errors = signal<Record<string, string>>({});
  protected readonly busy = signal(false);

  protected readOnly(): boolean { return this.course()?.fromLms === true; }

  ngOnInit(): void {
    const c = this.course();
    if (!c) return;
    this.title.set(c.title);
    this.provider.set(c.provider ?? '');
    this.direction.set(c.direction);
    this.format.set(c.format);
    this.hours.set(c.hours == null ? '' : String(num(c.hours)));
    this.dueDays.set(c.defaultDueDays == null ? '' : String(num(c.defaultDueDays)));
    this.url.set(c.url ?? '');
    this.description.set(c.description ?? '');
  }

  private validate(): Record<string, string> {
    const e: Record<string, string> = {};
    const req = this.i18n.translate('development.form.required');
    if (!this.readOnly()) {
      if (!this.title().trim()) e['title'] = req;
      const h = numberOrNull(this.hours());
      if (h !== null && (Number.isNaN(h) || h <= 0 || h > 1000)) e['hours'] = this.i18n.translate('development.catalog.errors.hours');
      if (this.url().trim() && !/^https:\/\//i.test(this.url().trim())) e['url'] = this.i18n.translate('development.catalog.errors.url');
    }
    const d = numberOrNull(this.dueDays());
    if (d !== null && (!Number.isInteger(d) || d < 1 || d > 365)) e['dueDays'] = this.i18n.translate('development.catalog.errors.dueDays');
    return e;
  }

  protected save(): void {
    const errors = this.validate();
    this.errors.set(errors);
    if (Object.keys(errors).length || this.busy()) return;
    const c = this.course();
    const body: LearningCourseBody = this.readOnly()
      ? { title: null, provider: null, format: null, hours: null, url: null, description: null, direction: this.direction(), defaultDueDays: numberOrNull(this.dueDays()), version: c?.version ?? null }
      : {
        title: this.title().trim(), provider: this.provider().trim() || null, direction: this.direction(), format: this.format(), hours: numberOrNull(this.hours()),
        url: this.url().trim() || null, description: this.description().trim() || null, defaultDueDays: numberOrNull(this.dueDays()), version: c?.version ?? null,
      };
    this.busy.set(true);
    const call = c ? this.api.updateLearningCourse({ id: c.id, body }) : this.api.createLearningCourse({ body });
    call.subscribe({
      next: (r) => { this.busy.set(false); this.toast.success(this.i18n.translate('development.catalog.saved')); this.saved.emit(r); },
      error: () => this.busy.set(false),
    });
  }
}
