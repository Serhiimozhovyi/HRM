import { ChangeDetectionStrategy, Component, OnInit, computed, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { EngagementFeatures } from '../engagement/engagement-common';
import { MANAGER_STYLES, ManagerInbox, ManagerScope, kyivToday } from './manager-common';

/**
 * «Кабінет керівника»: шапка з перемикачем підрозділу, датою «на сьогодні» й датою імпорту оргструктури, вкладки розділів.
 * Розділи, яких немає в `/scope.sections`, не показуються. Без налаштованої області — лише порожній стан.
 */
@Component({
  selector: 'app-manager-layout',
  imports: [UiPageHeader, UiFormField, UiEmptyState, UiButton, RouterOutlet, RouterLink, RouterLinkActive, TranslocoPipe, KyivDatePipe, HasPermissionDirective],
  template: `
    @if (!scope.loaded()) {
      <p class="mute" data-test="manager-loading">{{ 'app.loading' | transloco }}</p>
    } @else if (scope.off()) {
      <ui-empty-state icon="info" [title]="'manager.off.title' | transloco" [description]="'manager.off.text' | transloco" data-test="manager-off" />
    } @else if (scope.failed() || !scope.scope()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="manager-failed">
        <button uiButton type="button" (click)="retry()">{{ 'manager.failed.retry' | transloco }}</button>
      </ui-empty-state>
    } @else {
      <ui-page-header [title]="title()" [subtitle]="'manager.subtitle' | transloco">
        @if (scope.scope()!.roots.length > 1) {
          <ui-form-field #dp [label]="'manager.department' | transloco">
            <select [id]="dp.controlId" (change)="scope.select($any($event.target).value)" data-test="department-select">
              <option value="" [selected]="scope.departmentId() === null">{{ 'manager.allDepartments' | transloco }}</option>
              @for (r of scope.scope()!.roots; track r.id) { <option [value]="r.id" [selected]="scope.departmentId() === r.id">{{ r.name }}</option> }
            </select>
          </ui-form-field>
        }
        <a *hasPermission="perms.hrRequestCreate" uiButton routerLink="/hr-requests/new" data-test="new-hr-request">{{ 'manager.newHrRequest' | transloco }}</a>
        <a *hasPermission="perms.requisitionCreate" uiButton variant="primary" routerLink="/recruiting/requisitions/new" data-test="new-requisition">{{ 'manager.newRequisition' | transloco }}</a>
      </ui-page-header>

      <p class="meta" data-test="freshness">
        <span>{{ 'manager.asOf' | transloco: { date: (today | kyivDate) } }}</span> ·
        @if (scope.scope()!.dataFreshness.structure.importedAt; as at) {
          <span>{{ 'manager.freshness' | transloco: { date: (at | kyivDate) } }}</span>
        } @else {
          <span>{{ 'manager.noImport' | transloco }}</span>
        }
      </p>

      @if (!scope.scope()!.scopeConfigured) {
        <ui-empty-state icon="info" [title]="'manager.emptyScope.title' | transloco"
                        [description]="scope.scope()!.emptyStateMessage || ('manager.emptyScope.text' | transloco)" data-test="empty-scope">
          <a uiButton routerLink="/manager/inbox" data-test="empty-scope-inbox">{{ 'manager.tabs.inbox' | transloco }}</a>
        </ui-empty-state>
      } @else {
        <nav class="tabs" [attr.aria-label]="'manager.title' | transloco">
          <a routerLink="/manager" routerLinkActive="on" [routerLinkActiveOptions]="{ exact: true }" data-test="tab-home">{{ 'manager.tabs.home' | transloco }}</a>
          <a routerLink="/manager/inbox" data-test="tab-inbox">{{ 'manager.tabs.inbox' | transloco }}@if (inbox.total()) { <span class="cnt">{{ inbox.total() }}</span> }</a>
          @if (scope.sections().team) { <a routerLink="/manager/team" routerLinkActive="on" data-test="tab-team">{{ 'manager.tabs.team' | transloco }}</a> }
          @if (scope.sections().team) { <a routerLink="/manager/deadlines" routerLinkActive="on" data-test="tab-deadlines">{{ 'manager.tabs.deadlines' | transloco }}</a> }
          <a *hasPermission="perms.learningTeamRead" routerLink="/manager/training" routerLinkActive="on" data-test="tab-training">{{ 'manager.tabs.training' | transloco }}</a>
          @if (scope.sections().absences) { <a routerLink="/manager/absences" routerLinkActive="on" data-test="tab-absences">{{ 'manager.tabs.absences' | transloco }}</a> }
          @if (scope.sections().risks) { <a routerLink="/manager/risks" routerLinkActive="on" data-test="tab-risks">{{ 'manager.tabs.risks' | transloco }}</a> }
          @if (scope.sections().people) { <a routerLink="/manager/people" routerLinkActive="on" data-test="tab-people">{{ 'manager.tabs.people' | transloco }}</a> }
          @if (scope.sections().vacancies) { <a routerLink="/manager/vacancies" routerLinkActive="on" data-test="tab-vacancies">{{ 'manager.tabs.vacancies' | transloco }}</a> }
          @if (scope.sections().newcomers) { <a routerLink="/manager/newcomers" routerLinkActive="on" data-test="tab-newcomers">{{ 'manager.tabs.newcomers' | transloco }}</a> }
          @if (engagement.kpiOn()) { <a routerLink="/manager/kpi" routerLinkActive="on" data-test="tab-kpi">{{ 'manager.tabs.kpi' | transloco }}</a> }
          @if (engagement.enpsOn()) { <a *hasPermission="perms.engagementResultRead" routerLink="/manager/engagement" routerLinkActive="on" data-test="tab-engagement">{{ 'manager.tabs.engagement' | transloco }}</a> }
          @if (engagement.agendaOn()) { <a routerLink="/manager/agenda" routerLinkActive="on" data-test="tab-agenda">{{ 'manager.tabs.agenda' | transloco }}</a> }
        </nav>
        <router-outlet />
      }
    }
  `,
  styles: `${MANAGER_STYLES}
    .meta { margin: -8px 0 12px; font-size: 12px; color: var(--ui-mute); }
    .tabs { display: flex; flex-wrap: wrap; gap: 0 4px; border-bottom: 1px solid var(--ui-line); margin: 0 0 16px; }
    .tabs a { text-decoration: none; padding: 8px 10px; font-size: 13px; font-weight: 500; color: var(--ui-ink-2); border-bottom: 2px solid transparent; margin-bottom: -1px; }
    .tabs a.on { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
    .tabs .cnt { margin-left: 6px; font: 11px var(--ui-mono); color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerLayout implements OnInit {
  protected readonly scope = inject(ManagerScope);
  protected readonly inbox = inject(ManagerInbox);
  protected readonly engagement = inject(EngagementFeatures);
  protected readonly perms = PERMISSIONS;
  protected readonly today = kyivToday();

  private readonly i18n = inject(TranslocoService);
  protected readonly title = computed(() => {
    const base = this.i18n.translate('manager.title');
    const name = this.scope.rootName();
    return name ? `${base} · ${name}` : base;
  });

  ngOnInit(): void {
    void this.scope.load();
    void this.inbox.refresh();
    void this.engagement.load();
    void this.engagement.loadManager();
  }

  protected retry(): void {
    this.scope.clear();
    void this.scope.load();
  }
}
