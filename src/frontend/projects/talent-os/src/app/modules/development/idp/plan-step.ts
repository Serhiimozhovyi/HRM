import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentPlanDto, DevelopmentService } from 'api';
import { UiButton, UiDateInput, UiDialog, UiDrawer, UiFormField, UiToastService } from 'ui';
import { DEV_STYLES, DevErrors, quiet, today } from '../team/dev-common';
import { addMonths } from './plan-create';

export type PlanStepKind = 'activate' | 'review' | 'close' | 'cancel';

/** Крок плану: активація, перегляд, закриття чи скасування. Коментар бачить працівник, тож підказка про це завжди поруч. */
@Component({
  selector: 'app-plan-step',
  imports: [NgTemplateOutlet, TranslocoPipe, UiDrawer, UiDialog, UiButton, UiFormField, UiDateInput],
  template: `
    @if (kind() === 'review') {
      <ui-drawer [title]="'devTeam.step.review.title' | transloco" [width]="520" (closed)="closed.emit()">
        <ng-container [ngTemplateOutlet]="body" />
        <div uiDrawerActions class="row"><ng-container [ngTemplateOutlet]="buttons" /></div>
      </ui-drawer>
    } @else {
      <ui-dialog [title]="'devTeam.step.' + kind() + '.title' | transloco" (closed)="closed.emit()">
        <ng-container [ngTemplateOutlet]="body" />
        <div uiDialogActions class="row"><ng-container [ngTemplateOutlet]="buttons" /></div>
      </ui-dialog>
    }
    <ng-template #body>
      <p>{{ 'devTeam.step.' + textKey() + '.text' | transloco }}</p>
      @if (kind() !== 'activate') {
        <ui-form-field #c [label]="'devTeam.step.comment' | transloco" [required]="needsComment()" [hint]="kind() === 'cancel' && !needsComment() ? '' : ('devTeam.plan.visibleHint' | transloco)"
          [error]="submitted() && missing() ? ('devTeam.step.needComment' | transloco) : ''">
          <textarea [id]="c.controlId" rows="4" maxlength="4000" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="step-comment"></textarea>
        </ui-form-field>
      }
      @if (kind() === 'review') {
        <ui-form-field #n [label]="'devTeam.step.next' | transloco" [hint]="'devTeam.step.nextHint' | transloco">
          <ui-date-input [inputId]="n.controlId" [min]="today" [max]="latest" [value]="next()" (valueChange)="next.set($event)" />
        </ui-form-field>
      }
      @if (error()) { <p class="error" role="alert" data-test="step-error">{{ error() }}</p> }
    </ng-template>
    <ng-template #buttons>
      <button uiButton [variant]="kind() === 'cancel' ? 'danger' : 'primary'" type="button" [disabled]="busy()" (click)="save()" data-test="step-save">{{ 'devTeam.step.' + kind() + '.save' | transloco }}</button>
      <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.back' | transloco }}</button>
    </ng-template>
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PlanStep {
  readonly plan = input.required<DevelopmentPlanDto>();
  readonly kind = input.required<PlanStepKind>();
  readonly closed = output<void>();
  readonly saved = output<DevelopmentPlanDto>();
  /** План змінив хтось інший: сторінка перечитує його. */
  readonly conflict = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  protected readonly today = today();
  protected readonly latest = addMonths(this.today, 12);
  protected readonly comment = signal('');
  protected readonly next = signal('');
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  /** Чернетку працівник не бачив: її скасовують без пояснення. */
  protected readonly needsComment = computed(() => this.kind() !== 'activate' && (this.kind() !== 'cancel' || this.plan().status === 'active'));
  protected readonly textKey = computed(() => (this.kind() === 'cancel' && this.plan().status === 'draft' ? 'cancelDraft' : this.kind()));

  protected missing(): boolean { return this.needsComment() && !this.comment().trim(); }

  protected save(): void {
    this.submitted.set(true);
    if (this.missing() || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const { id, version } = this.plan();
    const comment = this.comment().trim() || null;
    const kind = this.kind();
    const call = kind === 'activate' ? this.api.activateDevelopmentPlan({ id, body: { version } }, quiet())
      : kind === 'review' ? this.api.reviewDevelopmentPlan({ id, body: { comment, nextReviewOn: this.next() || null, version } }, quiet())
        : kind === 'close' ? this.api.closeDevelopmentPlan({ id, body: { comment, version } }, quiet())
          : this.api.cancelDevelopmentPlan({ id, body: { comment, version } }, quiet());
    call.subscribe({
      next: (p) => { this.toast.success(this.i18n.translate(`devTeam.step.${kind}.done`)); this.saved.emit(p); },
      error: (e: unknown) => {
        this.busy.set(false);
        this.error.set(this.errors.text(e));
        // Введений коментар лишається: після перечитування плану його можна надіслати ще раз.
        if (this.errors.isConflict(e)) this.conflict.emit();
      },
    });
  }
}
