import { ChangeDetectionStrategy, Component, OnInit, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { filter, map } from 'rxjs';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { PsychFeatures } from '../psych/psych-features';
import { EngagementFeatures } from '../engagement/engagement-common';
import { MANAGER_STYLES, ManagerScope, kyivToday } from './manager-common';

interface CabinetPage { key: string; url: string; label: string }
interface CabinetGroup { key: string; label: string; pages: CabinetPage[] }

/**
 * «Кабінет керівника»: шапка з перемикачем підрозділу, датою «на сьогодні» й датою імпорту оргструктури, вкладки розділів.
 * Сторінки зібрано в шість груп; у групі з кількома сторінками нижче є другий рядок. «Вхідні» — у головному меню.
 * Розділи, яких немає в `/scope.sections`, не показуються. Без налаштованої області — лише порожній стан.
 */
@Component({
  selector: 'app-manager-layout',
  imports: [UiPageHeader, UiFormField, UiEmptyState, UiButton, RouterOutlet, RouterLink, TranslocoPipe, KyivDatePipe, HasPermissionDirective],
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
          @for (g of groups(); track g.key) {
            <a [routerLink]="g.pages[0].url" [class.on]="g === group()" [attr.aria-current]="g === group() && g.pages.length === 1 ? 'page' : null" [attr.data-test]="'tab-' + g.key">{{ g.label }}</a>
          }
        </nav>
        @if (group(); as g) {
          @if (g.pages.length > 1) {
            <nav class="ui-seg sub" [attr.aria-label]="g.label">
              @for (p of g.pages; track p.key) {
                <a [routerLink]="p.url" [class.on]="p.key === page()" [attr.aria-current]="p.key === page() ? 'page' : null" [attr.data-test]="'sub-' + p.key">{{ p.label }}</a>
              }
            </nav>
          }
        }
        <router-outlet />
      }
    }
  `,
  styles: `${MANAGER_STYLES}
    .meta { margin: -8px 0 12px; font-size: 12px; color: var(--ui-mute); }
    .sub { margin: -4px 0 14px; }
    .sub a { display: inline-flex; align-items: center; height: 28px; padding: 0 12px; border-radius: 6px; color: var(--ui-mute); font: 500 13px var(--ui-sans); text-decoration: none; }
    .sub a:hover { color: var(--ui-ink); }
    .sub a.on { background: var(--ui-bg); color: var(--ui-ink); box-shadow: var(--ui-shadow-1); }
    .tabs { display: flex; flex-wrap: wrap; gap: 0 4px; border-bottom: 1px solid var(--ui-line); margin: 0 0 16px; }
    .tabs a { text-decoration: none; padding: 8px 10px; font-size: 13px; font-weight: 500; color: var(--ui-ink-2); border-bottom: 2px solid transparent; margin-bottom: -1px; }
    .tabs a.on { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerLayout implements OnInit {
  protected readonly scope = inject(ManagerScope);
  protected readonly engagement = inject(EngagementFeatures);
  private readonly psych = inject(PsychFeatures);
  protected readonly perms = PERMISSIONS;
  protected readonly today = kyivToday();

  private readonly i18n = inject(TranslocoService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly path = toSignal(
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd), map((e) => e.urlAfterRedirects.split(/[?#]/)[0])), { initialValue: this.router.url.split(/[?#]/)[0] });

  protected readonly groups = computed<CabinetGroup[]>(() => {
    const s = this.scope.sections();
    const e = this.engagement;
    const has = (p: string) => this.auth.hasPermission(p);
    const page = (on: boolean | undefined, key: string): CabinetPage[] => (on ? [{ key, url: key === 'home' ? '/manager' : `/manager/${key}`, label: this.i18n.translate(`manager.tabs.${key}`) }] : []);
    const group = (key: string, ...pages: CabinetPage[][]): CabinetGroup => {
      const list = pages.flat();
      // Єдина доступна сторінка групи підписана власною назвою.
      return { key, pages: list, label: list.length === 1 ? list[0].label : this.i18n.translate(`manager.tabGroups.${key}`) };
    };
    return [
      group('home', page(true, 'home')),
      group('team', page(s.team, 'team'), page(s.absences, 'absences'), page(s.team, 'deadlines')),
      group('hiring', page(s.vacancies, 'vacancies'), page(s.newcomers, 'newcomers')),
      group('growth', page(s.people, 'people'), page(has(PERMISSIONS.learningTeamRead), 'training')),
      group('metrics', page(e.kpiOn(), 'kpi'), page(e.enpsOn() && has(PERMISSIONS.engagementResultRead), 'engagement'), page(s.risks, 'risks'), this.psych.statsOn() && has(PERMISSIONS.psychStatsRead) ? [{ key: 'psychStats', url: '/reports/psych-stats', label: this.i18n.translate('nav.items.psychStats') }] : []),
      group('agenda', page(e.agendaOn(), 'agenda')),
    ].filter((g) => g.pages.length > 0);
  });
  protected readonly page = computed(() => this.groups().flatMap((g) => g.pages).find((p) => p.url === this.path())?.key ?? null);
  protected readonly group = computed(() => this.groups().find((g) => g.pages.some((p) => p.key === this.page())) ?? null);
  protected readonly title = computed(() => {
    const base = this.i18n.translate('manager.title');
    const name = this.scope.rootName();
    return name ? `${base} · ${name}` : base;
  });

  ngOnInit(): void {
    void this.scope.load();
    void this.psych.load();
    void this.engagement.load();
    void this.engagement.loadManager();
  }

  protected retry(): void {
    this.scope.clear();
    void this.scope.load();
  }
}
