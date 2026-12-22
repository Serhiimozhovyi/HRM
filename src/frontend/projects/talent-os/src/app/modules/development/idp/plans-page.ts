import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentPlanSummaryDto, DevelopmentService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiPageHeader, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { listState } from '../../../core/list-state';
import { DEV_STYLES, DevLookups, LoadProblem, loadProblem, problemOf, quiet } from '../team/dev-common';
import { PlanCreate } from './plan-create';
import { PLAN_TONES } from './plan-page';
import { DevelopmentNav } from '../development-nav';

/** «Плани розвитку» (`/development/idps`): плани людей своєї області, крім власного. */
@Component({
  selector: 'app-plans-page',
  imports: [DevelopmentNav, TranslocoPipe, RouterLink, KyivDatePipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiStatusBadge, UiEmptyState, PlanCreate],
  template: `
    <ui-page-header [title]="'devTeam.plans.title' | transloco" [subtitle]="'devTeam.plans.subtitle' | transloco">
      @if (!problem()) { <button uiButton variant="primary" type="button" (click)="creating.set(true)" data-test="plans-create">{{ 'devTeam.plans.create' | transloco }}</button> }
    </ui-page-header>
    <app-development-nav />
    @if (problem(); as p) {
      <ui-empty-state icon="alert" [title]="'devTeam.load.' + p | transloco" [attr.data-test]="'plans-' + p">
        @if (p !== 'off') { <button uiButton type="button" (click)="load(false)">{{ 'devTeam.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      <div class="ui-filters">
        <select [attr.aria-label]="'devTeam.plans.col.status' | transloco" (change)="set({ status: $any($event.target).value, due: '' })" data-test="plans-status">
          @for (x of statuses; track x) { <option [value]="x" [selected]="x === (ls.v('status') || 'open')">{{ 'devTeam.plans.st.' + x | transloco }}</option> }
        </select>
        @if (lookups.departments().length > 1) {
          <select [attr.aria-label]="'devTeam.department' | transloco" (change)="set({ department: $any($event.target).value })">
            <option value="">{{ 'devTeam.anyDepartment' | transloco }}</option>
            @for (d of lookups.departments(); track d.id) { <option [value]="d.id" [selected]="d.id === ls.v('department')">{{ d.name }}</option> }
          </select>
        }
        <label class="check"><input type="checkbox" [checked]="ls.flag('due')" (change)="set({ due: !ls.flag('due'), status: '' })" data-test="plans-due" />{{ 'devTeam.plans.due' | transloco }}</label>
      </div>
      <ui-data-table [columns]="columns()" [rows]="rows()" [caption]="'devTeam.plans.title' | transloco" [loading]="loading()" [hasMore]="!!cursor()" [clickable]="true" rowKey="id"
        [emptyTitle]="'devTeam.plans.empty' | transloco" [emptyDescription]="'devTeam.plans.emptyText' | transloco" (loadMore)="load(true)" (rowActivate)="open($event)">
        <ng-template uiCell="person" let-r>{{ r.person.fullName }}<br /><span class="ui-mute">{{ r.person.positionName }}</span></ng-template>
        <ng-template uiCell="period" let-r>{{ r.periodFrom | kyivDate }} – {{ r.periodTo | kyivDate }}</ng-template>
        <ng-template uiCell="status" let-r><ui-status-badge [tone]="tones[r.status] ?? 'neutral'">{{ 'devTeam.plans.st.' + r.status | transloco }}</ui-status-badge></ng-template>
        <ng-template uiCell="progress" let-r>{{ 'devTeam.progress' | transloco: { done: r.progress.done, total: r.progress.total } }}</ng-template>
        <ng-template uiCell="review" let-r>@if (r.status === 'active' && r.nextReviewOn) { <span [class.bad]="r.reviewDue">{{ r.nextReviewOn | kyivDate }}</span> } @else { — }</ng-template>
      </ui-data-table>
    }
    @if (creating()) { <app-plan-create (closed)="creating.set(false)" /> }
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PlansPage implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  protected readonly lookups = inject(DevLookups);
  protected readonly ls = listState('development-plans');
  protected readonly tones = PLAN_TONES;
  protected readonly statuses = ['open', 'draft', 'active', 'closed', 'cancelled', 'all'];
  protected readonly rows = signal<DevelopmentPlanSummaryDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly creating = signal(false);
  protected readonly columns = computed<UiColumn[]>(() => ['person', 'title', 'period', 'status', 'progress', 'review'].map((key) => ({ key, header: this.i18n.translate(`devTeam.plans.col.${key}`) })));
  private request = 0;

  ngOnInit(): void { this.lookups.loadDepartments(); this.load(false); }

  protected set(patch: Record<string, string | boolean>): void { void this.ls.set(patch); this.load(false); }
  protected open(r: DevelopmentPlanSummaryDto): void { this.ls.opened(r.id); void this.router.navigate(['/development/idps', r.id]); }

  protected load(more: boolean): void {
    const request = ++this.request;
    this.problem.set(null);
    this.loading.set(true);
    this.api.listDevelopmentPlans({
      status: this.ls.v('status') || undefined, departmentId: this.ls.v('department') || undefined, reviewDue: this.ls.flag('due') || undefined, cursor: more ? this.cursor() ?? undefined : undefined,
    }, quiet()).subscribe({
      next: (p) => {
        if (request !== this.request) return;
        this.rows.set(more ? [...this.rows(), ...p.items] : p.items);
        this.cursor.set(p.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(!more, !!p.nextCursor)) this.load(true);
      },
      error: (e: unknown) => {
        if (request !== this.request) return;
        this.loading.set(false);
        if (problemOf(e).code === 'department_not_found' && this.ls.v('department')) this.set({ department: '' });
        else this.problem.set(loadProblem(e));
      },
    });
  }
}
