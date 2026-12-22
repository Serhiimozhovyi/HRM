import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { IsActiveMatchOptions, RouterLink, RouterLinkActive } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS as P } from '../../core/permissions';
import { ADMIN_TABS } from './admin/admin-tabs';

/** Керує навчанням, а не лише переглядає каталог. */
const MANAGE = ADMIN_TABS.map((t) => t.permission).filter((p) => p !== P.learningCatalogRead);

/** Сторінки розділу; права — ті самі, що в маршрутах (`development.routes.ts`). Нова сторінка розділу додається сюди. */
const PAGES: readonly { key: string; url: string; perms: readonly string[]; unless?: readonly string[] }[] = [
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

/** Розділи «Розвитку й навчання» вкладками під заголовком: видно, де ви, і будь-який сусідній розділ — за один клік. */
@Component({
  selector: 'app-development-nav',
  imports: [RouterLink, RouterLinkActive, TranslocoPipe],
  template: `
    @if (pages.length > 1) {
      <nav [attr.aria-label]="'development.nav.label' | transloco">
        @for (p of pages; track p.key) {
          <a [routerLink]="p.url" [class.on]="current() === p.key" [attr.aria-current]="current() === p.key ? 'page' : null" routerLinkActive="on" ariaCurrentWhenActive="page" [routerLinkActiveOptions]="match" [attr.data-test]="'dev-nav-' + p.key">{{ 'development.nav.' + p.key | transloco }}</a>
        }
      </nav>
    }
  `,
  styles: `
    nav { display: flex; gap: 4px; flex-wrap: wrap; border-bottom: 1px solid var(--ui-line); margin: -4px 0 16px; }
    a { padding: 8px 12px; margin-bottom: -1px; font: 500 13px var(--ui-sans); color: var(--ui-mute); border-bottom: 2px solid transparent; text-decoration: none; border-radius: 6px 6px 0 0; }
    a:hover { color: var(--ui-ink); }
    a.on { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DevelopmentNav {
  private readonly auth = inject(AuthService);
  /** Фільтри й вигляд в адресі не знімають підсвічування вкладки. */
  protected readonly match: IsActiveMatchOptions = { paths: 'exact', queryParams: 'ignored', matrixParams: 'ignored', fragment: 'ignored' };
  /** Пункт сторінки, адреса якої не збігається з адресою пункту. */
  readonly current = input<string | null>(null);
  private readonly adminUrl = `/development/${ADMIN_TABS.find((t) => this.auth.hasPermission(t.permission))?.key}`;
  protected readonly pages = PAGES.filter((p) => p.perms.some((x) => this.auth.hasPermission(x)) && !p.unless?.some((x) => this.auth.hasPermission(x))).map((p) => ({ ...p, url: p.url || this.adminUrl }));
}
