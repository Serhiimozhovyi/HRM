import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { EngagementDepartmentDto, EngagementService, EnpsFiguresDto, EnpsOverviewDto, PlanActionDto, PlanDto } from 'api';
import { forkJoin } from 'rxjs';
import { UiButton, UiEmptyState, UiStatusBadge } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { ManagerScope, signed } from '../manager/manager-common';
import { ActionForm } from './action-form';
import { MANAGER_STYLES, isOff, lightTone, quiet } from './engagement-common';
import { EnpsChart } from './enps-chart';

/** Вкладка «eNPS і заходи»: показник підрозділу в динаміці, порівняння дочірніх підрозділів і план заходів зі світлофором. */
@Component({
  selector: 'app-engagement-page',
  imports: [TranslocoPipe, KyivDatePipe, RouterLink, UiButton, UiEmptyState, UiStatusBadge, HasPermissionDirective, EnpsChart, ActionForm],
  template: `
    @if (off()) { <ui-empty-state icon="info" [title]="'engagement.off' | transloco" data-test="engagement-off" /> }
    @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'engagement.failed' | transloco" data-test="engagement-failed"><button uiButton type="button" (click)="reload()">{{ 'engagement.retry' | transloco }}</button></ui-empty-state>
    } @else if (enps(); as e) {
      <div class="stack">
        @if (e.history.length === 0 && e.rows.length === 0) {
          <ui-empty-state icon="info" [title]="'engagement.enps.empty' | transloco" [description]="'engagement.enps.emptyText' | transloco" data-test="enps-empty">
            <a *hasPermission="perms.engagementSurveyManage" uiButton routerLink="/engagement/surveys">{{ 'engagement.surveys.title' | transloco }}</a>
          </ui-empty-state>
        } @else {
          @if (e.history[0]; as last) {
            <section class="card" data-test="enps-history">
              <h2>{{ 'engagement.enps.title' | transloco: { name: e.focusName } }}<span class="sp"></span>
                <a *hasPermission="perms.engagementSurveyManage" routerLink="/engagement/surveys">{{ 'engagement.surveys.title' | transloco }}</a></h2>
              <div class="split">
                <div class="now">
                  <b data-test="enps-score">{{ last.figures.score === null ? '—' : num(last.figures.score) }}</b>
                  <span class="mute small">{{ last.title }}, {{ last.closedAt | kyivDate }}</span>
                  @if (last.figures.score === null) { <p class="notice" data-test="enps-hidden">{{ 'engagement.enps.hiddenText' | transloco: { n: e.minGroup } }}</p> }
                  @else {
                    @if (delta() !== null) { <span class="small" data-test="enps-delta">{{ 'engagement.enps.delta' | transloco: { n: num(delta()) } }}</span> }
                    <dl>
                      <dt>{{ 'engagement.enps.promoters' | transloco }}</dt><dd>{{ last.figures.promoters }}</dd>
                      <dt>{{ 'engagement.enps.passives' | transloco }}</dt><dd>{{ last.figures.passives }}</dd>
                      <dt>{{ 'engagement.enps.detractors' | transloco }}</dt><dd>{{ last.figures.detractors }}</dd>
                      <dt>{{ 'engagement.enps.answered' | transloco }}</dt><dd>{{ 'engagement.enps.of' | transloco: { n: last.figures.responses, of: last.figures.invited } }}</dd>
                    </dl>
                  }
                </div>
                @if (e.history.length > 1) { <app-enps-chart [history]="e.history" /> }
              </div>
              @if (e.history.length > 1) {
                <details><summary>{{ 'engagement.enps.table' | transloco }}</summary>
                  <table class="t" data-test="enps-table"><thead><tr><th scope="col">{{ 'engagement.enps.survey' | transloco }}</th><th scope="col">{{ 'engagement.enps.closed' | transloco }}</th><th scope="col" class="num">eNPS</th><th scope="col" class="num">{{ 'engagement.enps.answered' | transloco }}</th></tr></thead>
                    <tbody>@for (p of e.history; track p.surveyId) { <tr><td>{{ p.title }}</td><td>{{ p.closedAt | kyivDate }}</td><td class="num">{{ score(p.figures) ?? ('engagement.hidden' | transloco) }}</td><td class="num">{{ p.figures.responses ?? '—' }}</td></tr> }</tbody></table>
                </details>
              }
              <p class="mute small foot">{{ 'engagement.enps.formula' | transloco }}</p>
            </section>
          }
          @if (e.rows.length) {
            <section class="card" data-test="enps-rows">
              <h2>{{ 'engagement.enps.byDepartment' | transloco }}</h2>
              <table class="t">
                <thead><tr><th scope="col">{{ 'engagement.department' | transloco }}</th><th scope="col" class="num">eNPS</th><th scope="col" class="num">{{ 'engagement.enps.previous' | transloco }}</th><th scope="col" class="num">{{ 'engagement.enps.answered' | transloco }}</th><th scope="col" class="num">{{ 'engagement.enps.invited' | transloco }}</th></tr></thead>
                <tbody>
                  @for (r of e.rows; track r.departmentId) {
                    <tr><td>{{ r.name }}</td>
                      <td class="num">@if (score(r.figures); as s) { <b>{{ s }}</b> } @else { <span class="mute">{{ 'engagement.hidden' | transloco }}</span> }</td>
                      <td class="num">{{ r.previousScore === null ? '—' : num(r.previousScore) }}</td><td class="num">{{ r.figures.responses ?? '—' }}</td><td class="num">{{ r.figures.invited }}</td></tr>
                  }
                </tbody>
              </table>
              <p class="mute small foot">{{ 'engagement.enps.smallGroups' | transloco: { n: e.minGroup } }}</p>
            </section>
          }
        }
        @if (plan(); as p) {
          <section class="card" data-test="plan">
            <h2>{{ 'engagement.plan.heading' | transloco }}
              @if (p.summary.total) {
                <span class="mute small" data-test="plan-summary">{{ 'engagement.plan.summary' | transloco: { done: p.summary.done, total: p.summary.total } }}</span>
                <span class="row lights">@for (l of ['red', 'yellow', 'green']; track l) { <ui-status-badge [tone]="tone(l)">{{ 'engagement.light.' + l | transloco }}: {{ $any(p.summary)[l] }}</ui-status-badge> }</span>
              }
              <span class="sp"></span>
              @if (canPlan && departments().length) { <button uiButton size="sm" type="button" (click)="open(null)" data-test="plan-add">{{ 'engagement.plan.add' | transloco }}</button> }
            </h2>
            @if (p.items.length) {
              <table class="t">
                <thead><tr><th scope="col">{{ 'engagement.plan.state' | transloco }}</th><th scope="col">{{ 'engagement.plan.title' | transloco }}</th><th scope="col">{{ 'engagement.department' | transloco }}</th><th scope="col">{{ 'engagement.plan.owner' | transloco }}</th><th scope="col">{{ 'engagement.plan.dueOn' | transloco }}</th></tr></thead>
                <tbody>
                  @for (a of p.items; track a.id) {
                    <tr data-test="plan-row">
                      <td><ui-status-badge [tone]="tone(a.light)">{{ (a.light === 'red' ? 'engagement.plan.overdue' : 'engagement.plan.st.' + a.status) | transloco }}</ui-status-badge></td>
                      <td>@if (canPlan) { <button class="linkbtn title" type="button" (click)="open(a)">{{ a.title }}</button> } @else { {{ a.title }} }</td>
                      <td>{{ a.departmentName }}</td><td>{{ a.ownerName ?? '—' }}</td><td>{{ a.dueOn | kyivDate }}</td>
                    </tr>
                  }
                </tbody>
              </table>
              <p class="mute small foot">{{ 'engagement.plan.legend' | transloco }}</p>
            } @else { <p class="mute" data-test="plan-empty">{{ 'engagement.plan.empty' | transloco }}</p> }
          </section>
        }
      </div>
    } @else { <p class="mute" role="status">{{ 'app.loading' | transloco }}</p> }
    @if (form(); as f) { <app-action-form [action]="f.action" [departments]="departments()" [preset]="scope.departmentId()" (closed)="form.set(null)" (saved)="form.set(null); loadPlan()" /> }
  `,
  styles: `${MANAGER_STYLES}
    .split { display: grid; grid-template-columns: 240px minmax(0, 720px); gap: 32px; align-items: start; }
    .now { display: flex; flex-direction: column; gap: 6px; } .now > b { font-size: 36px; line-height: 1.1; }
    dl { display: grid; grid-template-columns: 1fr auto; gap: 4px 12px; margin: 6px 0 0; font-size: 13px; } dt { color: var(--ui-mute); } dd { margin: 0; text-align: right; font-variant-numeric: tabular-nums; }
    .foot { margin: 0; } .lights { font-weight: 400; } summary { cursor: pointer; font-size: 13px; color: var(--ui-ink-2); }
    .title { font-size: 13px; text-align: left; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EngagementPage {
  private readonly api = inject(EngagementService);
  protected readonly scope = inject(ManagerScope);
  protected readonly perms = PERMISSIONS;
  protected readonly canPlan = inject(AuthService).hasPermission(PERMISSIONS.engagementPlanManage);
  protected readonly enps = signal<EnpsOverviewDto | null>(null);
  protected readonly plan = signal<PlanDto | null>(null);
  protected readonly departments = signal<EngagementDepartmentDto[]>([]);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly form = signal<{ action: PlanActionDto | null } | null>(null);
  protected readonly num = signed;
  protected readonly tone = lightTone;
  /** Зміна від попереднього опитування з показаним результатом. */
  protected readonly delta = computed(() => {
    const [now, ...before] = (this.enps()?.history ?? []).map((p) => p.figures.score);
    const prev = before.find((s) => s !== null);
    return now === null || now === undefined || prev === undefined || prev === null ? null : Number(now) - Number(prev);
  });
  private seq = 0;

  constructor() {
    if (this.canPlan) this.api.listPlanDepartments({}, quiet()).subscribe({ next: (d) => this.departments.set(d), error: () => undefined });
    effect(() => {
      const dep = this.scope.departmentId();
      untracked(() => this.load(dep));
    });
  }

  protected score(f: EnpsFiguresDto): string | null { return f.score === null ? null : signed(f.score); }
  protected open(action: PlanActionDto | null): void { this.form.set({ action }); }
  protected reload(): void { this.load(this.scope.departmentId()); }

  private load(departmentId: string | null): void {
    const id = ++this.seq;
    const p = departmentId ? { departmentId } : {};
    this.enps.set(null);
    this.failed.set(false);
    forkJoin({ enps: this.api.getEnpsOverview(p, quiet()), plan: this.api.getEngagementPlan(p, quiet()) }).subscribe({
      next: (r) => { if (id === this.seq) { this.enps.set(r.enps); this.plan.set(r.plan); } },
      error: (e: unknown) => { if (id === this.seq) { this.off.set(isOff(e)); this.failed.set(!isOff(e)); } },
    });
  }

  protected loadPlan(): void {
    const dep = this.scope.departmentId();
    this.api.getEngagementPlan(dep ? { departmentId: dep } : {}, quiet()).subscribe({ next: (p) => { if (dep === this.scope.departmentId()) this.plan.set(p); }, error: () => this.failed.set(true) });
  }
}
