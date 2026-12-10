import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { UiAppShell, UiIcon, UiNavGroup, UiNavItem } from 'ui';
import { AuthService } from '../core/auth/auth.service';
import { AiAvailability } from '../core/ai/ai-availability.service';
import { PERMISSIONS } from '../core/permissions';
import { CONTROL_PERMISSIONS } from '../modules/hr-control/control-common';
import { RealtimeService } from '../core/realtime/realtime.service';
import { ManagerInbox, ManagerScope } from '../modules/manager/manager-common';
import { DevelopmentFeatures } from '../modules/development/development-features';
import { PsychFeatures } from '../modules/psych/psych-features';
import { ControlFeatures } from '../modules/hr-control/control-features';
import { HrRequestsFeatures } from '../modules/hr-requests/hr-requests-features';
import { OffboardingFeatures } from '../modules/onboarding/offboarding/offboarding-features';
import { OnboardingFeatures } from '../modules/onboarding/onboarding-features';
import { NotificationBell } from './notification-bell';

@Component({
  selector: 'app-shell',
  imports: [UiAppShell, UiIcon, RouterOutlet, NotificationBell, TranslocoPipe],
  template: `
    <ui-app-shell [groups]="groups()" [brand]="'app.name' | transloco" [navLabel]="'nav.label' | transloco"
                  [skipLabel]="'nav.skip' | transloco">
      <div uiShellTopbar class="topbar">
        <app-notification-bell />
        <span class="user">{{ auth.user()?.name }}</span>
        <a class="logout" href="/bff/logout" (click)="psych.clear()" [attr.title]="'auth.logout' | transloco">
          <ui-icon name="log-out" /><span class="ui-sr-only">{{ 'auth.logout' | transloco }}</span>
        </a>
      </div>
      <router-outlet />
    </ui-app-shell>
  `,
  styles: `
    .topbar { display: contents; }
    .user { font-size: 13px; color: var(--ui-ink-2); }
    .logout { display: grid; place-items: center; width: 32px; height: 32px; border-radius: 7px; color: var(--ui-ink-2); }
    .logout:hover { background: var(--ui-bg-3); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Shell {
  protected readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly onboarding = inject(OnboardingFeatures);
  private readonly offboarding = inject(OffboardingFeatures);
  private readonly hrRequests = inject(HrRequestsFeatures);
  private readonly control = inject(ControlFeatures);
  private readonly development = inject(DevelopmentFeatures);
  protected readonly psych = inject(PsychFeatures);
  private readonly manager = inject(ManagerScope);
  private readonly inbox = inject(ManagerInbox);

  constructor() {
    // SignalR після входу (cookie-сесія) і стан доступності AI-типів для кнопок
    inject(RealtimeService).start();
    void inject(AiAvailability).load();
    void this.onboarding.load();
    void this.offboarding.load();
    void this.hrRequests.load();
    void this.control.load();
    void this.development.load();
    void this.psych.load();
    if (this.auth.hasPermission(PERMISSIONS.managerCabinetRead)) void this.manager.load();
    // Лічильник «Вхідні» оновлюється при зміні маршруту, без опитування.
    const router = inject(Router);
    router.events.pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd), takeUntilDestroyed()).subscribe(() => void this.inbox.refresh());
    void this.inbox.refresh();
  }

  /** «Розвиток»: пункти за дозволами й тоглами; без жодного доступного пункту лишається неактивний пункт-заглушка. */
  private developmentItems(slice: (icon: UiNavItem['icon'], key: string, link: string, permission: string) => UiNavItem[]): UiNavItem[] {
    const t = (k: string) => this.i18n.translate(k);
    const has = (p: string) => this.auth.hasPermission(p);
    const any = [PERMISSIONS.learningSelf, PERMISSIONS.learningTeamRead, PERMISSIONS.learningAssignmentManage, PERMISSIONS.learningRequestHandle, PERMISSIONS.learningLmsImport].some(has);
    if (!any || !this.development.moduleOn()) return [{ label: t('nav.items.development'), icon: 'graduation', disabled: true, disabledHint: t('nav.soon') }];
    return [
      ...slice('graduation', 'myLearning', '/me/learning', PERMISSIONS.learningSelf),
      ...slice('users', 'developmentTeam', '/development/team', PERMISSIONS.learningTeamRead),
      ...(has(PERMISSIONS.learningTeamRead) || has(PERMISSIONS.learningCatalogManage) ? slice('file-text', 'developmentCatalog', '/development/catalog', PERMISSIONS.learningCatalogRead) : []),
      ...slice('clipboard-list', 'developmentAssignments', '/development/assignments', PERMISSIONS.learningAssignmentManage),
      ...(this.development.requestsOn() ? slice('file-plus', 'developmentRequests', '/development/requests', PERMISSIONS.learningRequestHandle) : []),
      ...slice('refresh', 'developmentLms', '/development/lms', PERMISSIONS.learningLmsImport),
    ];
  }

  /**
   * Меню за прототипом. Пункти зрізу активні за наявності дозволу (без нього — приховані);
   * решта показані неактивними до наступних зрізів.
   */
  protected readonly groups = computed<UiNavGroup[]>(() => {
    const t = (k: string) => this.i18n.translate(k);
    const soon = t('nav.soon');
    const off = (icon: UiNavItem['icon'], key: string): UiNavItem =>
      ({ label: t(`nav.items.${key}`), icon, disabled: true, disabledHint: soon });
    const slice = (icon: UiNavItem['icon'], key: string, link: string, permission: string): UiNavItem[] =>
      this.auth.hasPermission(permission) ? [{ label: t(`nav.items.${key}`), icon, link }] : [];
    const g = (key: string, items: UiNavItem[]): UiNavGroup => ({ label: t(`nav.groups.${key}`), items });

    return [
      g('work', [
        { label: t('nav.items.home'), icon: 'home', link: '/' },
        this.inbox.off() ? off('bell', 'inbox') : { label: t('nav.items.inbox'), icon: 'bell', link: '/manager/inbox', badge: this.inbox.total() },
      ]),
      g('recruiting', [
        ...slice('file-text', 'requisitions', '/recruiting/requisitions', PERMISSIONS.requisitionRead),
        ...slice('briefcase', 'vacancies', '/recruiting/vacancies', PERMISSIONS.vacancyRead),
        ...slice('users', 'candidates', '/recruiting/candidates', PERMISSIONS.candidateRead),
        ...slice('clipboard-list', 'questionnaires', '/portal/questionnaires', PERMISSIONS.questionnaireRead),
        ...slice('shield', 'securityQueue', '/security/questionnaires', PERMISSIONS.questionnaireSecurity),
        off('calendar', 'interviews'),
      ]),
      g('staff', [
        ...slice('file-up', 'orgImport', '/org/import', PERMISSIONS.orgImport),
        ...(this.onboarding.moduleOn() ? [
          ...slice('log-in', 'onboarding', '/onboarding', PERMISSIONS.onboardingCaseRead),
          ...slice('clipboard-list', 'onboardingTasks', '/onboarding/tasks', PERMISSIONS.onboardingTaskExecute),
          ...slice('file-text', 'onboardingTemplates', '/onboarding/templates', PERMISSIONS.onboardingTemplateRead),
          ...(this.onboarding.cabinetOn() ? [
            ...slice('home', 'myPlan', '/my', PERMISSIONS.onboardingMyPlan),
            ...(this.onboarding.hasMentees() ? slice('users', 'myMentees', '/my/mentees', PERMISSIONS.onboardingMyPlan) : []),
          ] : []),
        ] : []),
        ...(this.offboarding.moduleOn() ? [
          ...slice('log-out', 'offboarding', '/offboarding', PERMISSIONS.offboardingCaseRead),
          ...(this.offboarding.hasMyExit() ? slice('log-out', 'myExit', '/my-exit', PERMISSIONS.offboardingMyExit) : []),
        ] : []),
        off('file-text', 'events'),
        ...(this.control.moduleOn() && CONTROL_PERMISSIONS.some((p) => this.auth.hasPermission(p))
          ? [{ label: t('nav.items.hrControl'), icon: 'calendar' as const, link: '/hr-control' }] : []),
        // Військовий облік бачать лише військово-облікові ролі.
        ...slice('shield', 'military', '/military', PERMISSIONS.militaryRead),
      ]),
      g('people', [
        ...(this.manager.off() ? [] : slice('network', 'manager', '/manager', PERMISSIONS.managerCabinetRead)),
        ...(this.hrRequests.moduleOn() ? slice('clipboard-list', 'hrRequests', '/hr-requests', PERMISSIONS.hrRequestRead) : []),
        ...this.developmentItems(slice),
        // Психологічна служба: для працівника — «Підтримка» (запис), для психолога — робочий простір; пункти за тоглами ховаються.
        ...(this.psych.selfBookingOn() ? slice('heart', 'care', '/care', PERMISSIONS.psychBookingSelf) : []),
        ...(this.psych.workspaceOn() ? slice('heart', 'psychology', '/psych', PERMISSIONS.psychWorkspace) : []),
        ...(!this.auth.hasPermission(PERMISSIONS.psychBookingSelf) && !this.auth.hasPermission(PERMISSIONS.psychWorkspace) ? [off('heart', 'psychology')] : []),
        off('medal', 'veterans'),
      ]),
      g('analytics', [
        off('chart', 'reports'),
        ...(this.offboarding.moduleOn() ? slice('chart', 'exitAnalytics', '/offboarding/analytics', PERMISSIONS.offboardingAnalyticsRead) : []),
        ...(this.psych.statsOn() ? slice('chart', 'psychStats', '/reports/psych-stats', PERMISSIONS.psychStatsRead) : []),
        ...slice('settings', 'processes', '/admin/processes', PERMISSIONS.processRunManage),
        ...slice('toggle', 'toggles', '/admin/toggles', PERMISSIONS.togglesRead),
        ...slice('bot', 'aiAgents', '/admin/ai', PERMISSIONS.aiAgentClientManage),
      ]),
    ].filter((grp) => grp.items.length > 0);
  });
}
