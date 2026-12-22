import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OnboardingService } from 'api';
import { UiButton, UiDialog, UiFormField, UiDateInput } from 'ui';
import { KyivDatePipe, kyivDate } from '../../../core/format/format.pipes';
import { trimOrNull } from '../common';

/** `YYYY-MM-DD` + N днів (UTC-арифметика над календарною датою, без часових поясів). */
export function addDays(date: string, days: number): string {
  const d = new Date(`${date}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

/**
 * Рішення керівника по випробувальному терміну: «пройшов», «продовжити» (нова дата в межах ліміту), «завершити достроково».
 * Готовність 1–5 обов'язкова для кожного рішення й без значення за замовчуванням: керівник обирає її явно. Помилки бекенду
 * (ліміт; 409 — інше рішення, поки попереднє не підтверджено: його скидає кадровик) показує інтерцептор.
 */
@Component({
  selector: 'app-decision-dialog',
  imports: [UiDateInput, KyivDatePipe, TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'onboarding.decision.dialog.' + decision() | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <form id="decision-form" class="stack" (submit)="$event.preventDefault(); submit()" novalidate>
        <ui-form-field #rd [label]="'onboarding.decision.readiness' | transloco" [required]="true" [error]="readinessError() ? ('app.required' | transloco) : ''">
            <select [id]="rd.controlId" (change)="readiness.set($any($event.target).value)" data-test="decision-readiness">
              <option value="">—</option>
              @for (n of [1, 2, 3, 4, 5]; track n) { <option [value]="n">{{ n }}</option> }
            </select>
          </ui-form-field>
        @if (decision() === 'extended') {
          <ui-form-field #ne [label]="'onboarding.decision.newEnd' | transloco" [required]="true"
                         [hint]="'onboarding.decision.newEndHint' | transloco: { max: maxDate() | kyivDate }" [error]="endError()">
            <ui-date-input [inputId]="ne.controlId" [min]="minDate()" [max]="maxDate()" (valueChange)="newEnd.set($event)" data-test="decision-new-end" />
          </ui-form-field>
        }
        <ui-form-field #cm [label]="'onboarding.decision.comment' | transloco">
          <textarea [id]="cm.controlId" rows="3" maxlength="2000" (input)="comment.set($any($event.target).value)" data-test="decision-comment"></textarea>
        </ui-form-field>
        <p class="ui-mute small">{{ 'onboarding.decision.orderNote' | transloco }}</p>
      </form>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton [variant]="decision() === 'terminated_early' ? 'danger' : 'primary'" type="submit" form="decision-form" [disabled]="busy()" data-test="decision-confirm">
          {{ 'onboarding.decision.confirm.' + decision() | transloco }}
        </button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.stack { display: flex; flex-direction: column; gap: 12px; } .small { font-size: 12px; margin: 0; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DecisionDialog {
  readonly caseId = input.required<string>();
  readonly decision = input.required<'passed' | 'extended' | 'terminated_early'>();
  /** Поточний кінець випробувального терміну й дата виходу — для меж нової дати. */
  readonly currentEnd = input<string | null>(null);
  readonly startDate = input<string | null>(null);
  readonly maxDays = input(180);

  readonly decided = output<void>();
  readonly closed = output<void>();

  private readonly api = inject(OnboardingService);
  private readonly i18n = inject(TranslocoService);
  protected readonly busy = signal(false);
  protected readonly readiness = signal('');
  protected readonly newEnd = signal('');
  protected readonly comment = signal('');
  private readonly tried = signal(false);

  protected readonly minDate = computed(() => (this.currentEnd() ? addDays(this.currentEnd()!, 1) : ''));
  /** Ліміт: `start + maxDays − 1` (день виходу — перший день). */
  protected readonly maxDate = computed(() => (this.startDate() ? addDays(this.startDate()!, this.maxDays() - 1) : ''));
  protected readonly readinessError = () => this.tried() && !this.readiness();
  protected readonly endError = (): string => {
    if (!this.tried()) return '';
    const v = this.newEnd();
    if (!v) return this.i18n.translate('app.required');
    if ((this.minDate() && v < this.minDate()) || (this.maxDate() && v > this.maxDate())) {
      return this.i18n.translate('onboarding.decision.newEndInvalid', { min: kyivDate(this.minDate()), max: kyivDate(this.maxDate()) });
    }
    return '';
  };

  protected submit(): void {
    this.tried.set(true);
    const d = this.decision();
    if (!this.readiness() || (d === 'extended' && this.endError()) || this.busy()) return;
    this.busy.set(true);
    this.api.decideOnboardingProbation({
      id: this.caseId(),
      body: {
        decision: d, newEndDate: d === 'extended' ? this.newEnd() : null, readiness: Number(this.readiness()),
        comment: trimOrNull(this.comment()),
      },
    }).subscribe({ next: () => { this.busy.set(false); this.decided.emit(); }, error: () => this.busy.set(false) });
  }
}
