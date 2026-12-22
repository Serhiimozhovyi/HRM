import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentPlanDto, DevelopmentService } from 'api';
import { UiBadgeTone, UiButton, UiEmptyState, UiPageHeader, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { DEV_STYLES, DevErrors, LoadProblem, loadProblem, quiet } from '../team/dev-common';
import { PlanEditor } from './plan-editor';
import { PlanGoals } from './plan-goals';
import { PlanStep, PlanStepKind } from './plan-step';

export const PLAN_TONES: Record<string, UiBadgeTone> = { draft: 'neutral', active: 'accent', closed: 'ok', cancelled: 'neutral' };

/** План розвитку працівника (`/development/idps/:id`) для того, хто його веде. */
@Component({
  selector: 'app-plan-page',
  imports: [TranslocoPipe, RouterLink, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, UiStatusBadge, PlanGoals, PlanEditor, PlanStep],
  template: `
    @if (problem(); as p) {
      <ui-page-header [title]="'devTeam.plan.title' | transloco" />
      <ui-empty-state icon="alert" [title]="'devTeam.load.' + p | transloco" [attr.data-test]="'plan-' + p">
        @if (p === 'failed') { <button uiButton type="button" (click)="load()">{{ 'devTeam.retry' | transloco }}</button> }
        <a uiButton routerLink="/development/idps">{{ 'devTeam.plans.back' | transloco }}</a>
      </ui-empty-state>
    } @else if (plan(); as p) {
      <ui-page-header [title]="p.title" [subtitle]="[p.person.fullName, p.person.positionName, p.departmentName].filter(present).join(', ')">
        <a routerLink="/development/idps">{{ 'devTeam.plans.back' | transloco }}</a>
        @if (p.status === 'draft' || p.status === 'active') {
          <button uiButton variant="ghost" type="button" (click)="step.set('cancel')" data-test="do-cancel">{{ 'devTeam.step.cancel.save' | transloco }}</button>
          <button uiButton type="button" (click)="editing.set(true)" data-test="do-edit">{{ 'devTeam.plan.edit' | transloco }}</button>
        }
        @if (p.status === 'draft') { <button uiButton variant="primary" type="button" [disabled]="!ready(p)" (click)="step.set('activate')" data-test="do-activate">{{ 'devTeam.step.activate.save' | transloco }}</button> }
        @if (p.status === 'active') {
          <button uiButton type="button" (click)="step.set('close')" data-test="do-close">{{ 'devTeam.step.close.save' | transloco }}</button>
          <button uiButton variant="primary" type="button" (click)="step.set('review')" data-test="do-review">{{ 'devTeam.plan.review' | transloco }}</button>
        }
      </ui-page-header>
      @if (p.warnings.includes('idp_text_mentions_reserve') && (p.status === 'draft' || p.status === 'active')) { <p class="note" role="note" data-test="plan-warning">{{ 'devTeam.plan.reserveWarning' | transloco }}</p> }
      @if (p.status === 'draft' && !ready(p)) { <p class="note" data-test="plan-empty">{{ 'devTeam.plan.emptyDraft' | transloco }}</p> }
      <dl class="facts" data-test="plan-facts">
        <dt>{{ 'devTeam.plans.col.status' | transloco }}</dt><dd><ui-status-badge [tone]="tones[p.status] ?? 'neutral'">{{ 'devTeam.plans.st.' + p.status | transloco }}</ui-status-badge>
          @if (p.cancelReason === 'employment_ended') { <span class="ui-mute">{{ 'devTeam.plan.leftCompany' | transloco }}</span> }</dd>
        <dt>{{ 'devTeam.plans.col.period' | transloco }}</dt><dd>{{ p.periodFrom | kyivDate }} – {{ p.periodTo | kyivDate }}</dd>
        <dt>{{ 'devTeam.plans.col.progress' | transloco }}</dt><dd>{{ 'devTeam.progress' | transloco: { done: p.progress.done, total: p.progress.total } }}</dd>
        @if (p.ownerName) { <dt>{{ 'devTeam.plan.owner' | transloco }}</dt><dd>{{ p.ownerName }}</dd> }
        @if (p.status === 'active') {
          <dt>{{ 'devTeam.plan.ack' | transloco }}</dt><dd data-test="plan-ack">@if (p.acknowledgedAt) { {{ p.acknowledgedAt | kyivDate }} } @else { {{ (p.changedSinceAcknowledged ? 'devTeam.plan.ackAgain' : 'devTeam.plan.ackNone') | transloco }} }</dd>
          @if (p.nextReviewOn) { <dt>{{ 'devTeam.plans.col.review' | transloco }}</dt><dd [class.bad]="p.reviewDue">{{ p.nextReviewOn | kyivDate }}</dd> }
        }
      </dl>
      <app-plan-goals [goals]="p.goals" [reviews]="p.reviews" [manage]="p.status === 'active'" [busy]="busy()" (completed)="mark($event, true)" (reopened)="mark($event, false)" />
      @if (editing()) { <app-plan-editor [plan]="p" (closed)="editing.set(false)" (saved)="apply($event)" (conflict)="editing.set(false); load()" /> }
      @if (step(); as s) { <app-plan-step [plan]="p" [kind]="s" (closed)="step.set(null)" (saved)="apply($event)" (conflict)="load()" /> }
    } @else { <p class="hint">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: [DEV_STYLES, `
    .facts { margin-bottom: 16px; }
    .note { border: 1px solid var(--ui-warn); border-radius: var(--ui-r); background: var(--ui-warn-2); padding: 8px 12px; margin: 0 0 12px; font-size: 13px; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PlanPage {
  /** Параметр маршруту. */
  readonly id = input.required<string>();
  private readonly api = inject(DevelopmentService);
  private readonly errors = inject(DevErrors);
  protected readonly tones = PLAN_TONES;
  protected readonly present = Boolean;
  protected readonly plan = signal<DevelopmentPlanDto | null>(null);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly editing = signal(false);
  protected readonly step = signal<PlanStepKind | null>(null);
  protected readonly busy = signal(false);

  constructor() {
    effect(() => { this.id(); untracked(() => { this.plan.set(null); this.editing.set(false); this.step.set(null); this.load(); }); });
  }

  /** Активувати можна план, де є хоч одна дія. */
  protected ready(p: DevelopmentPlanDto): boolean { return Number(p.progress.total) > 0; }

  protected load(): void {
    const id = this.id();
    this.problem.set(null);
    this.api.getDevelopmentPlan({ id }, quiet()).subscribe({
      next: (p) => { if (id === this.id()) this.plan.set(p); },
      error: (e: unknown) => { if (id === this.id()) this.problem.set(loadProblem(e)); },
    });
  }

  protected apply(p: DevelopmentPlanDto): void { this.plan.set(p); this.editing.set(false); this.step.set(null); }

  protected mark(actionId: string, done: boolean): void {
    const p = this.plan();
    if (!p || this.busy()) return;
    this.busy.set(true);
    const params = { id: p.id, actionId, body: { version: p.version } };
    (done ? this.api.completeDevelopmentAction(params, quiet()) : this.api.reopenDevelopmentAction(params, quiet())).subscribe({
      next: (x) => { this.busy.set(false); this.plan.set(x); },
      error: (e: unknown) => { this.busy.set(false); this.errors.show(e); this.load(); },
    });
  }
}
