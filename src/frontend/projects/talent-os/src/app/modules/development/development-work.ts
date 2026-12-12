import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { HomeQueue } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';

/** Будь-яке з прав робочих черг навчання. */
export const LEARNING_WORK_PERMISSIONS = [PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage];

/**
 * «Розвиток і навчання» (F-108): три черги — запити на навчання, пакети автопризначень, ІПР на перегляд.
 * Прямі адреси з «Вхідних» (`/development/requests/:id` тощо) відкривають тут панель пункту; деталі окремо не читаються,
 * тож при вимкненому модулі черга показує «вимкнено» без запиту деталей.
 */
@Component({
  selector: 'app-development-work',
  imports: [TranslocoPipe, UiPageHeader, HomeQueue],
  template: `
    <ui-page-header [title]="'development.work.title' | transloco" [subtitle]="'development.work.subtitle' | transloco" />
    @if (has(perms.learningRequestHandle)) { <app-home-queue [config]="requests" /> }
    @if (has(perms.learningRuleManage)) { <app-home-queue [config]="runs" /> }
    @if (has(perms.learningIdpManage)) { <app-home-queue [config]="plans" /> }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DevelopmentWork {
  private readonly auth = inject(AuthService);
  private readonly sources = inject(HomeSources);
  protected readonly perms = PERMISSIONS;
  protected readonly requests = this.sources.learningRequests();
  protected readonly runs = this.sources.learningRuns();
  protected readonly plans = this.sources.learningPlans();
  protected has(p: string): boolean { return this.auth.hasPermission(p); }
}
