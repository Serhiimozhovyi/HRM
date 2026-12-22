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
import { PsychFeatures } from '../modules/psych/psych-features';
import { AssessmentFeatures } from '../modules/assessments/assessments-common';
import { ControlFeatures } from '../modules/hr-control/control-features';
import { HrEventsFeatures } from '../modules/hr-events/hr-events-features';
import { HrRequestsFeatures } from '../modules/hr-requests/hr-requests-features';
import { OffboardingFeatures } from '../modules/onboarding/offboarding/offboarding-features';
import { OnboardingFeatures } from '../modules/onboarding/onboarding-features';
import { PayrollFeatures } from '../modules/payroll/payroll-features';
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
  private readonly hrEvents = inject(HrEventsFeatures);
  private readonly control = inject(ControlFeatures);
  private readonly payroll = inject(PayrollFeatures);
  private readonly assessments = inject(AssessmentFeatures);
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
    void this.hrEvents.load();
    void this.control.load();
    void this.assessments.load();
    void this.psych.load();
    void this.payroll.load();
    if (this.auth.hasPermission(PERMISSIONS.managerCabinetRead)) void this.manager.load();
    // Лічильник «Вхідні» оновлюється при зміні маршруту, без опитування.
    const router = inject(Router);
    router.events.pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd), takeUntilDestroyed()).subscribe(() => void this.inbox.refresh());
    void this.inbox.refresh();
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
        // Свої анкети оцінки 360 чи відкритий результат: пункт є, лише коли є що показати.
        ...(this.assessments.hasOwn() ? [{ label: t('nav.items.myAssessments'), icon: 'clipboard-list' as const, link: '/me/assessments' }] : []),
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
          ...slice('calendar', 'caseControl', '/onboarding/control', PERMISSIONS.onboardingCaseManage),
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
        // Кадрові події: пункт лише з правом читання журналу й увімкненим тоглом.
        ...(this.hrEvents.moduleOn() ? slice('file-text', 'events', '/hr-events', PERMISSIONS.hrEventRead) : []),
        ...(this.control.moduleOn() && CONTROL_PERMISSIONS.some((p) => this.auth.hasPermission(p))
          ? [{ label: t('nav.items.hrControl'), icon: 'calendar' as const, link: '/hr-control' }] : []),
        // Військовий облік бачать лише військово-облікові ролі.
        ...slice('shield', 'military', '/military', PERMISSIONS.militaryRead),
      ]),
      g('people', [
        ...(this.manager.off() ? [] : slice('network', 'manager', '/manager', PERMISSIONS.managerCabinetRead)),
        ...(this.hrRequests.moduleOn() ? slice('clipboard-list', 'hrRequests', '/hr-requests', PERMISSIONS.hrRequestRead) : []),
        // Розвиток і навчання (F-108): робочі черги для ролей навчання; іншим — неактивний пункт.
        // Ті самі дозволи, що й у guard маршруту /development; hradmin із самим читанням заходів веде одразу на «Заходи».
        ...([PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage, PERMISSIONS.learningEventsRead].some((p) => this.auth.hasPermission(p))
          ? [{ label: t('nav.items.development'), icon: 'graduation' as const, link: this.developmentLink() }] : [off('graduation', 'development')]),
        ...slice('graduation', 'myLearning', '/me/learning', PERMISSIONS.learningSelf),
        ...(this.assessments.moduleOn() ? [
          ...slice('star', 'assessments', '/development/assessments', PERMISSIONS.assessmentManage),
          ...slice('star', 'teamAssessments', '/development/assessments/team', PERMISSIONS.assessmentRead),
        ] : []),
        // Психологічна служба: для працівника — «Підтримка» (запис), для психолога — робочий простір; пункти за тоглами ховаються.
        ...(this.psych.selfBookingOn() ? slice('heart', 'care', '/care', PERMISSIONS.psychBookingSelf) : []),
        ...(this.psych.workspaceOn() ? slice('heart', 'psychology', '/psych', PERMISSIONS.psychWorkspace) : []),
        ...(!this.auth.hasPermission(PERMISSIONS.psychBookingSelf) && !this.auth.hasPermission(PERMISSIONS.psychWorkspace) ? [off('heart', 'psychology')] : []),
        // Супровід ветеранів (F-109): черги координатора й керівника напряму; іншим — неактивний пункт.
        ...([PERMISSIONS.veteransCaseWrite, PERMISSIONS.veteransCaseAssign, PERMISSIONS.veteransSuggestionHandle, PERMISSIONS.veteransPostReview].some((p) => this.auth.hasPermission(p))
          ? [{ label: t('nav.items.veterans'), icon: 'medal' as const, link: '/veterans' }] : [off('medal', 'veterans')]),
      ]),
      g('analytics', [
        // HR-метрики (R-MET): кожен показник має свій дозвіл, тож пункт — за будь-яким із них; іншим — неактивний пункт.
        ...([PERMISSIONS.hrMetricsRead, PERMISSIONS.hrMetricsExits, PERMISSIONS.hrMetricsAbsence, PERMISSIONS.hrMetricsMilitary].some((p) => this.auth.hasPermission(p))
          ? [{ label: t('nav.items.hrMetrics'), icon: 'chart' as const, link: '/reports/hr-metrics' }] : [off('chart', 'reports')]),
        // Алерти HR-метрик і реєстр окладів нижче вилки (F-110, F-303).
        ...([PERMISSIONS.hrMetricAlertRead, PERMISSIONS.hrMetricAlertPay, PERMISSIONS.salaryRead].some((p) => this.auth.hasPermission(p))
          ? [{ label: t('nav.items.hrAlerts'), icon: 'bell' as const, link: '/reports/hr-metrics/alerts' }] : []),
        ...(this.payroll.on() ? slice('chart', 'payroll', '/payroll', PERMISSIONS.payrollRead) : []),
        ...(this.offboarding.moduleOn() ? slice('chart', 'exitAnalytics', '/offboarding/analytics', PERMISSIONS.offboardingAnalyticsRead) : []),
        ...(this.psych.statsOn() ? slice('chart', 'psychStats', '/reports/psych-stats', PERMISSIONS.psychStatsRead) : []),
        ...slice('settings', 'processes', '/admin/processes', PERMISSIONS.processRunManage),
        ...slice('toggle', 'toggles', '/admin/toggles', PERMISSIONS.togglesRead),
        ...slice('bot', 'aiAgents', '/admin/ai', PERMISSIONS.aiAgentClientManage),
      ]),
    ].filter((grp) => grp.items.length > 0);
  });

  /** «Розвиток»: ролям навчання — черги; з самим читанням заходів (hradmin, рішення 2026-12-14) — одразу «Заходи». */
  protected developmentLink(): string {
    return [PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage].some((p) => this.auth.hasPermission(p))
      ? '/development' : '/development/events';
  }
}
