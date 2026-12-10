import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService } from 'api';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { CoursePicker } from './course-picker';
import { dateOrNull, num } from './development-common';

/** «Рекомендувати курс» (керівник, HRBP): курс каталогу й необов'язковий дедлайн для вибраних працівників (до 50). Обов'язкових призначень керівник не робить. */
@Component({
  selector: 'app-recommend-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField, CoursePicker],
  template: `
    <ui-dialog [title]="'development.recommend.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <p class="mute" data-test="recommend-who">{{ 'development.recommend.who' | transloco: { n: personIds().length } }}</p>
      <app-course-picker [label]="'development.recommend.course' | transloco" [(courseId)]="courseId" [error]="missing() ? ('development.form.required' | transloco) : ''" />
      <ui-form-field #d [label]="'development.recommend.due' | transloco" [hint]="'development.recommend.dueHint' | transloco">
        <input [id]="d.controlId" type="date" (input)="dueOn.set($any($event.target).value)" data-test="recommend-due" />
      </ui-form-field>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="recommend-cancel">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="recommend-confirm">{{ 'development.recommend.confirm' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RecommendDialog {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  readonly personIds = input.required<readonly string[]>();
  readonly done = output<void>();
  readonly closed = output<void>();

  protected readonly courseId = signal('');
  protected readonly dueOn = signal('');
  protected readonly missing = signal(false);
  protected readonly busy = signal(false);

  protected submit(): void {
    if (!this.courseId()) { this.missing.set(true); return; }
    this.busy.set(true);
    this.api.recommendLearning({ body: { courseId: this.courseId(), personIds: [...this.personIds()], dueOn: dateOrNull(this.dueOn()) } }).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.toast.success(this.i18n.translate('development.recommend.done', { created: num(r.created), skipped: num(r.skipped) }));
        this.done.emit();
      },
      error: () => this.busy.set(false),
    });
  }
}
