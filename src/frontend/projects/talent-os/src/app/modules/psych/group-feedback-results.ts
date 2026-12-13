import { ChangeDetectionStrategy, Component, OnChanges, inject, input, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { GroupEventDto, GroupFeedbackResultDto, PsychologyService } from 'api';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PSYCH_STYLES, num } from './psych-common';

/**
 * Вкладка «Опитування» картки заходу (TDD «Психологія, зріз 3», PR 5): до закриття вікна — лише строк, без кількості відповідей
 * (запит не надсилається); після закриття — кількість, середня й розподіл 1–5 від порогу малих груп, коментарі — за окремим порогом.
 */
@Component({
  selector: 'app-group-feedback-results',
  imports: [TranslocoPipe, KyivDatePipe],
  template: `
    <section class="stack" data-test="feedback">
      @if (!event().feedbackClosesAt) {
        <p class="ui-mute" data-test="feedback-not-open">{{ 'psych.groups.feedback.notOpen' | transloco }}</p>
      } @else if (!event().feedbackClosedAt) {
        <p class="ui-mute" data-test="feedback-open">{{ 'psych.groups.feedback.open' | transloco: { date: (event().feedbackClosesAt! | kyivDate) } }}</p>
      } @else if (result(); as r) {
        @if (r.state === 'too_few') {
          <p class="ui-mute" data-test="feedback-too-few">{{ 'psych.groups.feedback.tooFew' | transloco: { min: n(r.minGroup) } }}</p>
        } @else {
          <dl class="card" data-test="feedback-result">
            <dt>{{ 'psych.groups.feedback.count' | transloco }}</dt><dd data-test="feedback-count">{{ n(r.count) }}</dd>
            <dt>{{ 'psych.groups.feedback.avg' | transloco }}</dt><dd data-test="feedback-avg">{{ n(r.avg) }}</dd>
          </dl>
          @if (r.distribution; as dist) {
            <ul class="list" data-test="feedback-distribution">
              @for (c of dist; track $index) {
                <li><span class="grow">{{ 'psych.groups.feedback.score' | transloco: { score: $index + 1 } }}</span><strong>{{ n(c) }}</strong></li>
              }
            </ul>
          } @else {
            <p class="ui-mute small" data-test="feedback-distribution-hidden">{{ 'psych.groups.feedback.distributionHidden' | transloco }}</p>
          }
          @switch (r.commentsState) {
            @case ('shown') {
              <h4>{{ 'psych.groups.feedback.comments' | transloco }}</h4>
              <ul class="list">
                @for (c of r.comments ?? []; track $index) { <li data-test="feedback-comment">{{ c }}</li> }
              </ul>
            }
            @default {
              <p class="ui-mute small" data-test="feedback-comments-hidden">{{ 'psych.groups.feedback.commentsState.' + r.commentsState | transloco }}</p>
            }
          }
        }
      }
    </section>
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class GroupFeedbackResults implements OnChanges {
  private readonly api = inject(PsychologyService);
  readonly event = input.required<GroupEventDto>();
  protected readonly result = signal<GroupFeedbackResultDto | null>(null);

  ngOnChanges(): void {
    this.result.set(null);
    const e = this.event();
    if (e.feedbackClosedAt) this.api.getPsychGroupFeedback({ id: e.id }).subscribe({ next: (r) => this.result.set(r) });
  }

  protected n(v: number | string | null | undefined): number { return v == null ? 0 : num(v); }
}
