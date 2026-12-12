import { ChangeDetectionStrategy, Component, effect, inject, input, output, signal, untracked } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingService } from 'api';
import { UiButton, UiFormField, UiToastService } from 'ui';
import { ManagerInbox } from '../manager/manager-common';

/**
 * Рішення керівника по фіналісту прямо з панелі (F-006): «Погодити» або «Відмовити» з обов'язковим коментарем.
 * Викликає чинне рішення для цього найму; після успіху оновлюються черга, «Вхідні» й лічильник меню.
 * Оцінка інтерв'ю (scorecard) — окрема дія в картці найму.
 */
@Component({
  selector: 'app-decision-action',
  imports: [ReactiveFormsModule, RouterLink, TranslocoPipe, UiButton, UiFormField],
  template: `
    <section class="dec" data-test="hq-decision">
      <h3>{{ 'home.queue.common.decision.title' | transloco }}</h3>
      <ui-form-field #cf [label]="'home.queue.common.decision.comment' | transloco"
                     [error]="missing() ? ('home.queue.common.decision.commentRequired' | transloco) : ''">
        <textarea [id]="cf.controlId" [formControl]="comment" rows="3" data-test="hq-decision-comment"></textarea>
      </ui-form-field>
      <div class="actions">
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="decide('approve')" data-test="hq-approve">
          {{ 'home.queue.common.decision.approve' | transloco }}</button>
        <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="decide('reject')" data-test="hq-reject">
          {{ 'home.queue.common.decision.reject' | transloco }}</button>
        @if (fullLink(); as l) {
          <a uiButton variant="ghost" [routerLink]="l" class="push" data-test="hq-scorecard">{{ 'home.queue.common.decision.scorecard' | transloco }}</a>
        }
      </div>
    </section>
  `,
  styles: `
    h3 { font-size: 13px; font-weight: 600; margin: 0 0 8px; }
    .dec { display: flex; flex-direction: column; gap: 8px; }
    .actions { display: flex; gap: 8px; align-items: center; } .push { margin-left: auto; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DecisionAction {
  readonly applicationId = input.required<string>();
  /** Повна картка найму (там же оцінка інтерв'ю), якщо екран доступний. */
  readonly fullLink = input<string | null>(null);
  readonly done = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly counter = inject(ManagerInbox);

  protected readonly comment = new FormControl('', { nonNullable: true });
  protected readonly busy = signal(false);
  protected readonly missing = signal(false);

  constructor() {
    // Панель перейшла до іншого фіналіста — коментар попереднього не переноситься.
    effect(() => { this.applicationId(); untracked(() => { this.comment.reset(''); this.missing.set(false); }); });
  }

  protected decide(decision: 'approve' | 'reject'): void {
    if (this.busy()) return;
    const text = this.comment.value.trim();
    if (decision === 'reject' && !text) { this.missing.set(true); return; }
    this.missing.set(false);
    this.busy.set(true);
    this.api.decideApplication({ id: this.applicationId(), body: { decision, comment: text || null } }).subscribe({
      next: () => {
        this.busy.set(false);
        this.comment.reset('');
        this.toast.success(this.i18n.translate('home.queue.common.decision.done'));
        void this.counter.refresh();
        this.done.emit();
      },
      // Помилку показує перехоплювач; коментар і пункт лишаються.
      error: () => this.busy.set(false),
    });
  }
}
