import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrRequestCardDto, HrRequestsService } from 'api';
import { UiButton, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { quiet, showProblem } from './hr-requests-common';

/**
 * Перевірка нового окладу C&B у запиті на переведення (БВ-2): стан бачать усі, хто бачить запит; пояснення C&B — лише HR (сервер не
 * віддає його керівнику); кнопки — лише C&B (`canReview`).
 */
@Component({
  selector: 'app-pay-review',
  imports: [TranslocoPipe, UiButton, UiFormField, UiStatusBadge, KyivDatePipe],
  template: `
    @if (review(); as r) {
      <section aria-labelledby="pay-review-title" data-test="pay-review">
        <div class="row">
          <h2 id="pay-review-title">{{ 'hrRequests.payReview.title' | transloco }}</h2>
          <ui-status-badge [tone]="tone()" data-test="pay-review-state">{{ 'hrRequests.payReview.state.' + r.state | transloco }}</ui-status-badge>
          @if (r.at) { <span class="mute">{{ r.byName }} · {{ r.at | kyivDate }}</span> }
        </div>
        @if (r.comment) { <p data-test="pay-review-comment">{{ r.comment }}</p> }
        @if (card().status === 'in_approval') { <p class="mute">{{ 'hrRequests.payReview.next.' + r.state | transloco }}</p> }
        @if (r.canReview) {
          <ui-form-field #f [label]="'hrRequests.payReview.comment' | transloco" [hint]="'hrRequests.payReview.commentHint' | transloco"
            [error]="missing() ? ('hrRequests.payReview.commentRequired' | transloco) : ''">
            <textarea [id]="f.controlId" rows="2" maxlength="2000" [value]="text()" (input)="text.set($any($event.target).value); missing.set(false)"
              [attr.aria-invalid]="missing() ? 'true' : null" [attr.aria-describedby]="missing() ? f.controlId + '-error' : null" data-test="pay-review-text"></textarea>
          </ui-form-field>
          <div class="row">
            @if (r.state !== 'confirmed') { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="send(true)" data-test="pay-review-confirm">{{ 'hrRequests.payReview.confirm' | transloco }}</button> }
            @if (r.state !== 'declined') { <button uiButton type="button" [disabled]="busy()" (click)="send(false)" data-test="pay-review-decline">{{ 'hrRequests.payReview.decline' | transloco }}</button> }
          </div>
        }
      </section>
    }
  `,
  styles: `
    section { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; margin-bottom: 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    h2 { font-size: 14px; font-weight: 600; margin: 0; }
    p { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
    .mute { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PayReview {
  readonly card = input.required<HrRequestCardDto>();
  readonly reviewed = output<HrRequestCardDto>();

  private readonly api = inject(HrRequestsService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly review = computed(() => this.card().payReview);
  protected readonly tone = computed(() => ({ confirmed: 'ok', declined: 'bad' } as const)[this.review()?.state as 'confirmed' | 'declined'] ?? 'warn');
  protected readonly text = signal('');
  protected readonly missing = signal(false);
  protected readonly busy = signal(false);

  protected send(confirm: boolean): void {
    if (this.busy()) return;
    const comment = this.text().trim();
    if (!confirm && !comment) { this.missing.set(true); return; }
    this.busy.set(true);
    this.api.reviewHrRequestPay({ id: this.card().id, body: { confirm, comment: comment || null } }, quiet()).subscribe({
      next: (c) => {
        this.busy.set(false);
        this.text.set('');
        this.toast.success(this.i18n.translate(confirm ? 'hrRequests.payReview.confirmed' : 'hrRequests.payReview.declined'));
        this.reviewed.emit(c);
      },
      error: (e) => { this.busy.set(false); showProblem(this.toast, this.i18n, e); },
    });
  }
}
