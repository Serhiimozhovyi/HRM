import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { HomeQueue } from '../home/home-queue';
import { FULL_LIMIT } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';
import { ADMIN_TABS } from './admin/admin-tabs';

/** Будь-яке з прав робочих черг навчання. */
export const LEARNING_WORK_PERMISSIONS = [PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage, PERMISSIONS.learningCatalogManage, PERMISSIONS.learningEventsManage, PERMISSIONS.learningEventsReport, PERMISSIONS.learningEventsRead];

/**
 * «Розвиток і навчання» (F-108): три черги — запити на навчання, пакети автопризначень, ІПР на перегляд.
 * Прямі адреси з «Вхідних» (`/development/requests/:id` тощо) відкривають тут панель пункту; деталі окремо не читаються,
 * тож при вимкненому модулі черга показує «вимкнено» без запиту деталей.
 */
@Component({
  selector: 'app-development-work',
  imports: [TranslocoPipe, RouterLink, UiPageHeader, HomeQueue],
  template: `
    @if (focused(); as f) {
      <ui-page-header [title]="('home.queue.' + f.role + '.title') | transloco" [subtitle]="'development.work.subtitle' | transloco" data-test="dev-focused-header">
        <a routerLink="/development" data-test="dev-all-queues">{{ 'development.work.allQueues' | transloco }}</a>
      </ui-page-header>
      @if (has(f.perm)) { <app-home-queue [config]="f.config" [persistTile]="true" /> }
    } @else {
      <ui-page-header [title]="'development.work.title' | transloco" [subtitle]="'development.work.subtitle' | transloco">
        @if (adminLink; as link) { <a [routerLink]="link" data-test="dev-admin">{{ 'devAdmin.title' | transloco }}</a> }
        @if (has(perms.learningCatalogManage)) { <a routerLink="/development/training-types" data-test="dev-training-types">{{ 'development.types.open' | transloco }}</a> }
        @if (has(perms.learningEventsManage) || has(perms.learningEventsReport)) { <a routerLink="/development/needs" data-test="dev-needs">{{ 'development.need.open' | transloco }}</a> }
        @if (has(perms.learningEventsRead)) { <a routerLink="/development/events" data-test="dev-events">{{ 'development.events.open' | transloco }}</a> }
        @if (has(perms.learningTeamRead)) { <a routerLink="/development/team" data-test="dev-team">{{ 'devTeam.team.title' | transloco }}</a> }
        @if (has(perms.learningIdpManage)) { <a routerLink="/development/idps" data-test="dev-plans">{{ 'devTeam.plans.title' | transloco }}</a> }
        @if (has(perms.learningReserveRead) || has(perms.learningReserveManage)) { <a routerLink="/development/reserve" data-test="dev-reserve">{{ 'devTeam.reserve.title' | transloco }}</a> }
        @if (has(perms.learningEventsReport)) { <a routerLink="/development/dashboard" data-test="dev-dashboard">{{ 'development.dashboard.title' | transloco }}</a> }
      </ui-page-header>
      @if (has(perms.learningRequestHandle)) { <app-home-queue [config]="requests" /> }
      @if (has(perms.learningRuleManage)) { <app-home-queue [config]="runs" /> }
      @if (has(perms.learningIdpManage)) { <app-home-queue [config]="plans" /> }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DevelopmentWork {
  private readonly auth = inject(AuthService);
  private readonly sources = inject(HomeSources);
  protected readonly perms = PERMISSIONS;
  /** Перша доступна вкладка керування навчанням. */
  protected readonly adminLink = ADMIN_TABS.filter((t) => this.auth.hasPermission(t.permission)).map((t) => `/development/${t.key}`)[0];
  protected readonly requests = this.sources.learningRequests();
  protected readonly runs = this.sources.learningRuns();
  protected readonly plans = this.sources.learningPlans();
  private readonly query = toSignal(inject(ActivatedRoute).queryParamMap);
  /** Повний список однієї черги (`?queue=requests|runs|plans`): та сама черга з більшим лімітом, без посилання на себе. */
  private readonly full = {
    requests: { role: 'learningRequests', perm: PERMISSIONS.learningRequestHandle, config: { ...this.requests, all: undefined, limit: FULL_LIMIT } },
    runs: { role: 'learningRuns', perm: PERMISSIONS.learningRuleManage, config: { ...this.runs, all: undefined, limit: FULL_LIMIT } },
    plans: { role: 'learningPlans', perm: PERMISSIONS.learningIdpManage, config: { ...this.plans, all: undefined, limit: FULL_LIMIT } },
  } as const;
  protected readonly focused = computed(() => {
    const q = this.query()?.get('queue');
    return q && Object.hasOwn(this.full, q) ? this.full[q as keyof typeof this.full] : null;
  });
  protected has(p: string): boolean { return this.auth.hasPermission(p); }
}
