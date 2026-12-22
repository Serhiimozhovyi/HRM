import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, MyDevelopmentPlanDto, MyDevelopmentPlansDto } from 'api';
import { UiButton, UiEmptyState, UiPageHeader, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { DEV_STYLES, DevErrors, LoadProblem, loadProblem, quiet } from '../team/dev-common';
import { PlanGoals } from './plan-goals';

/**
 * «Мій план розвитку» (`/me/idp`): власний активний план з ознайомленням і закриті плани. Лише те, що віддає `getMyDevelopmentPlan`:
 * про кадровий резерв тут немає й не має бути жодного слова.
 */
@Component({
  selector: 'app-my-plan',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, PlanGoals],
  template: `
    <ui-page-header [title]="'devTeam.mine.title' | transloco" [subtitle]="data()?.current?.title ?? ''" />
    @if (problem(); as p) {
      <ui-empty-state icon="alert" [title]="'devTeam.load.' + p | transloco" [attr.data-test]="'mine-' + p">
        @if (p !== 'off') { <button uiButton type="button" (click)="load()">{{ 'devTeam.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else if (data(); as d) {
      @if (!d.linked) {
        <ui-empty-state [title]="'development.mine.unlinkedTitle' | transloco" [description]="'devTeam.mine.unlinked' | transloco" data-test="mine-unlinked" />
      } @else {
        @if (d.current; as p) {
          @if (!p.acknowledgedAt) {
            <section class="ack" data-test="ack">
              <div><h3>{{ (p.changedSinceAcknowledged ? 'devTeam.mine.changed' : 'devTeam.mine.new') | transloco }}</h3><p>{{ 'devTeam.mine.ackText' | transloco }}</p></div>
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="acknowledge(p)" data-test="ack-save">{{ 'devTeam.mine.ack' | transloco }}</button>
            </section>
          }
          <dl class="facts">
            <dt>{{ 'devTeam.plans.col.period' | transloco }}</dt><dd>{{ p.periodFrom | kyivDate }} – {{ p.periodTo | kyivDate }}</dd>
            <dt>{{ 'devTeam.plans.col.progress' | transloco }}</dt><dd>{{ 'devTeam.progress' | transloco: { done: p.progress.done, total: p.progress.total } }}</dd>
            @if (p.ownerName) { <dt>{{ 'devTeam.plan.owner' | transloco }}</dt><dd>{{ p.ownerName }}</dd> }
            @if (p.nextReviewOn) { <dt>{{ 'devTeam.plans.col.review' | transloco }}</dt><dd>{{ p.nextReviewOn | kyivDate }}</dd> }
            @if (p.acknowledgedAt) { <dt>{{ 'devTeam.mine.acked' | transloco }}</dt><dd data-test="acked">{{ p.acknowledgedAt | kyivDate }}</dd> }
          </dl>
          <app-plan-goals [goals]="p.goals" [reviews]="p.reviews" />
        } @else { <ui-empty-state icon="graduation" [title]="'devTeam.mine.empty' | transloco" [description]="'devTeam.mine.emptyText' | transloco" data-test="mine-empty" /> }
        @if (d.closed.length > 0) {
          <h3 class="past">{{ 'devTeam.mine.closed' | transloco }}</h3>
          @for (p of d.closed; track p.id) {
            <details data-test="closed-plan"><summary>{{ p.title }}, {{ p.periodFrom | kyivDate }} – {{ p.periodTo | kyivDate }}</summary><app-plan-goals [goals]="p.goals" [reviews]="p.reviews" /></details>
          }
        }
      }
    } @else { <p class="hint">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: [DEV_STYLES, `
    .ack { display: flex; gap: 16px; align-items: center; justify-content: space-between; border: 1px solid var(--ui-acc); border-radius: var(--ui-r-2); background: var(--ui-bg); padding: 12px 16px; margin-bottom: 16px; font-size: 13px; }
    .facts { margin-bottom: 16px; }
    .past { margin: 24px 0 8px; }
    summary { cursor: pointer; padding: 8px 0; font-size: 13px; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyPlan {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  protected readonly data = signal<MyDevelopmentPlansDto | null>(null);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly busy = signal(false);

  constructor() { this.load(); }

  protected load(): void {
    this.problem.set(null);
    this.api.getMyDevelopmentPlan({}, quiet()).subscribe({ next: (d) => this.data.set(d), error: (e: unknown) => this.problem.set(loadProblem(e)) });
  }

  /** Підтверджується саме та версія, яку людина бачить: якщо план щойно змінили, показуємо свіжий і просимо прочитати ще раз. */
  protected acknowledge(p: MyDevelopmentPlanDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.acknowledgeMyDevelopmentPlan({ body: { version: p.version } }, quiet()).subscribe({
      next: (d) => { this.busy.set(false); this.data.set(d); this.toast.success(this.i18n.translate('devTeam.mine.ackDone')); },
      error: (e: unknown) => {
        this.busy.set(false);
        if (this.errors.isConflict(e)) this.toast.error(this.i18n.translate('devTeam.mine.ackConflict')); else this.errors.show(e);
        this.load();
      },
    });
  }
}
