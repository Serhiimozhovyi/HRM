import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS as P } from '../../core/permissions';
import { SectionNav, SectionPage, allowedPages } from '../../core/section-nav';
import { ADMIN_TABS } from './admin/admin-tabs';

/** Керує навчанням, а не лише переглядає каталог. */
const MANAGE = ADMIN_TABS.map((t) => t.permission).filter((p) => p !== P.learningCatalogRead);

/** Сторінки розділу; права — ті самі, що в маршрутах (`development.routes.ts`). Нова сторінка розділу додається сюди. */
const PAGES: readonly Omit<SectionPage, 'label'>[] = [
  { key: 'queues', url: '/development', perms: [P.learningRequestHandle, P.learningRuleManage, P.learningIdpManage] },
  // П'ять сторінок керування навчанням — один пункт (усередині в них власні вкладки); веде на першу дозволену.
  { key: 'admin', url: '', perms: MANAGE },
  { key: 'catalog', url: '/development/courses', perms: [P.learningCatalogRead], unless: MANAGE },
  { key: 'events', url: '/development/events', perms: [P.learningEventsRead] },
  { key: 'ratings', url: '/development/ratings', perms: [P.learningEventsManage] },
  { key: 'briefings', url: '/development/briefings', perms: [P.learningBriefingRecord] },
  { key: 'needs', url: '/development/needs', perms: [P.learningEventsManage, P.learningEventsReport] },
  { key: 'types', url: '/development/training-types', perms: [P.learningCatalogManage] },
  { key: 'team', url: '/development/team', perms: [P.learningTeamRead] },
  { key: 'idps', url: '/development/idps', perms: [P.learningIdpManage] },
  { key: 'reserve', url: '/development/reserve', perms: [P.learningReserveRead, P.learningReserveManage] },
  { key: 'dashboard', url: '/development/dashboard', perms: [P.learningEventsReport] },
  { key: 'reports', url: '/development/reports', perms: [P.learningEventsReport] },
];

/** Розділи «Розвитку й навчання». «Керування навчанням» веде на першу дозволену свою вкладку. */
@Component({
  selector: 'app-development-nav',
  imports: [SectionNav, TranslocoPipe],
  template: `<app-section-nav [pages]="pages" [label]="'development.nav.label' | transloco" [current]="current()" testPrefix="dev-nav-" />`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DevelopmentNav {
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  readonly current = input<string | null>(null);
  private readonly adminUrl = `/development/${ADMIN_TABS.find((t) => this.auth.hasPermission(t.permission))?.key}`;
  protected readonly pages = allowedPages(PAGES).map((p) => ({ ...p, url: p.url || this.adminUrl, label: this.i18n.translate(`development.nav.${p.key}`) }));
}
