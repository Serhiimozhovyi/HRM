import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentPlanActionDto, DevelopmentPlanGoalDto, DevelopmentPlanReviewDto } from 'api';
import { UiBadgeTone, UiButton, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { today } from '../team/dev-common';

/** Цілі й дії плану: один вигляд для того, хто веде план, і для самого працівника (без кнопок). */
@Component({
  selector: 'app-plan-goals',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiStatusBadge],
  template: `
    @for (g of shown(); track g.id) {
      <section class="goal" data-test="goal">
        <h2>{{ g.title }}<ui-status-badge [tone]="g.status === 'done' ? 'ok' : 'neutral'">{{ 'devTeam.item.' + g.status | transloco }}</ui-status-badge>
          @if (g.dueOn) { <span class="mute">{{ 'devTeam.until' | transloco }} {{ g.dueOn | kyivDate }}</span> }</h2>
        <ul>
          @for (a of g.actions; track a.id) {
            <li [class.off]="a.status === 'dropped'" [attr.data-test]="'action-' + a.id">
              <div class="what"><span>{{ name(a) }}</span>
                <span class="mute">{{ 'devTeam.kind.' + a.kind | transloco }}@if (a.dueOn) {, {{ 'devTeam.until' | transloco }} {{ a.dueOn | kyivDate }} }@if (a.doneOn) {, {{ 'devTeam.item.doneOn' | transloco }} {{ a.doneOn | kyivDate }} }</span>
                @if (a.blocked) { <span class="warn" data-test="blocked">{{ (manage() ? 'devTeam.plan.blocked' : 'devTeam.mine.blocked') | transloco }}</span> }
              </div>
              <ui-status-badge [tone]="tone(a)">{{ (late(a) ? 'devTeam.item.late' : 'devTeam.item.' + a.status) | transloco }}</ui-status-badge>
              @if (manage()) {
                @if (a.status === 'open' && !learning(a)) {
                  <button uiButton size="sm" type="button" [disabled]="busy()" (click)="completed.emit(a.id)" data-test="complete">{{ 'devTeam.plan.complete' | transloco }}</button>
                } @else if (a.status === 'done' && a.doneBy === 'user') {
                  <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy()" (click)="reopened.emit(a.id)" data-test="reopen">{{ 'devTeam.plan.reopen' | transloco }}</button>
                }
              }
            </li>
          } @empty { <li class="mute">{{ 'devTeam.plan.noActions' | transloco }}</li> }
        </ul>
      </section>
    }
    @if (reviews().length > 0) {
      <section data-test="reviews">
        <h2>{{ 'devTeam.plan.reviews' | transloco }}</h2>
        <ul>
          @for (r of reviews(); track r.id) {
            <li><div class="what"><span class="mute">{{ r.reviewedOn | kyivDate }}@if (r.byUserName) {, {{ r.byUserName }} }, {{ 'devTeam.progress' | transloco: { done: r.doneActions, total: r.totalActions } }}</span>
              <span class="text">{{ r.comment }}</span></div>
              @if (r.closing) { <ui-status-badge>{{ 'devTeam.plan.closing' | transloco }}</ui-status-badge> }</li>
          }
        </ul>
      </section>
    }
  `,
  styles: `
    :host { display: flex; flex-direction: column; gap: 12px; }
    section { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 16px; }
    h2 { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; margin: 0 0 6px; font-size: 14px; font-weight: 600; overflow-wrap: anywhere; }
    ul { list-style: none; margin: 0; padding: 0; font-size: 13px; }
    li { display: flex; gap: 12px; align-items: center; padding: 8px 0; border-top: 1px solid var(--ui-line); }
    .what { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; overflow-wrap: anywhere; }
    .text { white-space: pre-line; }
    .mute { color: var(--ui-mute); font-weight: 400; font-size: 12px; }
    .warn { color: var(--ui-warn); }
    .off .what { opacity: 0.6; text-decoration: line-through; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PlanGoals {
  readonly goals = input.required<readonly DevelopmentPlanGoalDto[]>();
  readonly reviews = input<readonly DevelopmentPlanReviewDto[]>([]);
  /** Кнопки «Виконано» й «Повернути»: лише активний план і той, хто його веде. */
  readonly manage = input(false);
  readonly busy = input(false);
  readonly completed = output<string>();
  readonly reopened = output<string>();
  protected readonly shown = computed(() => [...this.goals()].sort((a, b) => Number(a.status === 'dropped') - Number(b.status === 'dropped')));
  private readonly today = today();

  protected name(a: DevelopmentPlanActionDto): string { return [a.courseTitle ?? a.programTitle, a.title].filter(Boolean).join('. ') || '—'; }
  protected learning(a: DevelopmentPlanActionDto): boolean { return a.kind === 'course' || a.kind === 'program'; }
  protected late(a: DevelopmentPlanActionDto): boolean { return a.status === 'open' && !!a.dueOn && a.dueOn < this.today; }
  protected tone(a: DevelopmentPlanActionDto): UiBadgeTone { return a.status === 'done' ? 'ok' : this.late(a) ? 'bad' : 'neutral'; }
}
