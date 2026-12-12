import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { HomeQueue } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';
import { BelowRangeRegistry } from './below-range-registry';

/**
 * «Алерти HR-метрик» (F-110, F-303, F-304): черга алертів (Нові · Узяті до відома) і окремо реєстр окладів нижче вилки.
 * З алерту окладів переходу до реєстру немає до відповіді R4-1; реєстр — лише за `comp.salary.read`.
 */
@Component({
  selector: 'app-hr-alerts-page',
  imports: [TranslocoPipe, UiPageHeader, HomeQueue, BelowRangeRegistry],
  template: `
    <ui-page-header [title]="'reports.hrMetrics.alerts.title' | transloco" [subtitle]="'reports.hrMetrics.alerts.subtitle' | transloco" />
    @if (has(perms.hrMetricAlertRead) || has(perms.hrMetricAlertPay)) { <app-home-queue [config]="alerts" /> }
    @if (has(perms.salaryRead)) { <app-below-range-registry /> }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HrAlertsPage {
  private readonly auth = inject(AuthService);
  protected readonly perms = PERMISSIONS;
  protected readonly alerts = { ...inject(HomeSources).cnbAlerts(), all: undefined };
  protected has(p: string): boolean { return this.auth.hasPermission(p); }
}
