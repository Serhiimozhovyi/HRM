import { Injectable, computed, inject } from '@angular/core';
import { TranslocoService } from '@jsverse/transloco';
import { aliased, type UiIconName, type UiNavGroup, type UiNavItem } from 'ui';
import { AiAvailability } from '../core/ai/ai-availability.service';
import { AuthService } from '../core/auth/auth.service';
import { PERMISSIONS } from '../core/permissions';
import { AssessmentFeatures } from '../modules/assessments/assessments-common';
import { CONTROL_PERMISSIONS } from '../modules/hr-control/control-common';
import { ControlFeatures } from '../modules/hr-control/control-features';
import { EngagementFeatures } from '../modules/engagement/engagement-common';
import { HrEventsFeatures } from '../modules/hr-events/hr-events-features';
import { HrRequestsFeatures } from '../modules/hr-requests/hr-requests-features';
import { InterviewsFeatures } from '../modules/recruiting/interviews/interviews-features';
import { ManagerInbox, ManagerScope } from '../modules/manager/manager-common';
import { OffboardingFeatures } from '../modules/onboarding/offboarding/offboarding-features';
import { OnboardingFeatures } from '../modules/onboarding/onboarding-features';
import { PayrollFeatures } from '../modules/payroll/payroll-features';
import { PsychFeatures } from '../modules/psych/psych-features';
import { RewardFeatures } from '../modules/rewards/reward-features';
import { TelegramFeatures } from '../modules/telegram/telegram-features';

/** Дія «Створити»: меню «+» і пошук. */
export interface CreateAction { key: string; label: string; icon: UiIconName; link: string }

/** Права пункту «Розвиток». */
const DEVELOPMENT = [PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage, PERMISSIONS.learningEventsRead, PERMISSIONS.learningAssignmentManage, PERMISSIONS.learningLmsImport];
/** Сторінки без свого пункту меню підсвічують той, з якого на них заходять. */
export const NAV_ALIASES: Readonly<Record<string, string>> = { '/me/idp': '/me/learning', '/recruiting/applications': '/recruiting/vacancies' };

/** Другі клавіші переходів «G, потім …» (фізичні клавіші, тож працюють і в українській розкладці). */
export const GO_KEYS: Readonly<Record<string, string>> = {
  home: 'KeyH', inbox: 'KeyI', staffList: 'KeyL', requisitions: 'KeyR', vacancies: 'KeyV', candidates: 'KeyC', onboarding: 'KeyO', offboarding: 'KeyE',
  hrRequests: 'KeyQ', events: 'KeyK', manager: 'KeyM', development: 'KeyD', psychology: 'KeyP', military: 'KeyB', veterans: 'KeyW', hrMetrics: 'KeyA',
};

/**
 * Модель меню: одна для бічного меню, пошуку Ctrl+K і клавіш. Пункт є лише за дозволом і ввімкненою функцією;
 * неактивних «буде згодом» немає — розділ з'являється в меню разом із екраном.
 */
@Injectable({ providedIn: 'root' })
export class NavModel {
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly ai = inject(AiAvailability);
  private readonly onboarding = inject(OnboardingFeatures);
  private readonly offboarding = inject(OffboardingFeatures);
  private readonly hrRequests = inject(HrRequestsFeatures);
  private readonly hrEvents = inject(HrEventsFeatures);
  private readonly control = inject(ControlFeatures);
  private readonly payroll = inject(PayrollFeatures);
  private readonly assessments = inject(AssessmentFeatures);
  private readonly psych = inject(PsychFeatures);
  private readonly rewards = inject(RewardFeatures);
  private readonly interviews = inject(InterviewsFeatures);
  private readonly engagement = inject(EngagementFeatures);
  private readonly telegram = inject(TelegramFeatures);
  private readonly manager = inject(ManagerScope);
  private readonly inbox = inject(ManagerInbox);

  /** Стан функцій (тогли) й доступності AI — один раз після входу. */
  load(): void {
    for (const f of [this.ai, this.onboarding, this.offboarding, this.hrRequests, this.hrEvents, this.control, this.assessments, this.psych, this.payroll, this.interviews, this.rewards, this.engagement, this.telegram]) void f.load();
    if (this.auth.hasPermission(PERMISSIONS.managerCabinetRead)) void this.manager.load();
  }

  readonly groups = computed<UiNavGroup[]>(() => {
    const P = PERMISSIONS;
    const has = (...p: string[]) => p.some((x) => this.auth.hasPermission(x));
    const it = (on: boolean, key: string, icon: UiIconName, link: string, badge?: number | null): UiNavItem[] =>
      on ? [{ key, label: this.i18n.translate(`nav.items.${key}`), icon, link, badge, hint: this.hint(key) }] : [];
    const g = (key: string, ...items: UiNavItem[][]): UiNavGroup => ({ key, label: this.i18n.translate(`nav.groups.${key}`), items: items.flat() });
    const onb = this.onboarding.moduleOn();
    const off = this.offboarding.moduleOn();
    const asm = this.assessments.moduleOn();

    return [
      g('work',
        it(true, 'home', 'home', '/'),
        it(!this.inbox.off(), 'inbox', 'inbox', '/manager/inbox', this.inbox.total()),
      ),
      // Власні справи людини, незалежно від її ролі в HR.
      g('mine',
        it(onb && this.onboarding.cabinetOn() && has(P.onboardingMyPlan), 'myPlan', 'list-checks', '/my'),
        it(onb && this.onboarding.cabinetOn() && this.onboarding.hasMentees() && has(P.onboardingMyPlan), 'myMentees', 'users', '/my/mentees'),
        it(has(P.learningSelf), 'myLearning', 'book-open', '/me/learning'),
        // Свої анкети оцінки 360 чи відкритий результат: пункт є, лише коли є що показати.
        it(this.assessments.hasOwn(), 'myAssessments', 'star', '/me/assessments'),
        // «Ваша загальна винагорода»: пункт є, лише коли її вже надіслано.
        it(this.rewards.hasOwn(), 'myRewards', 'wallet', '/me/rewards'),
        it(this.psych.selfBookingOn() && has(P.psychBookingSelf), 'care', 'heart', '/care'),
        // Самозапис вимкнено, а бібліотека працює: той самий пункт веде одразу до матеріалів.
        it(!this.psych.selfBookingOn() && this.psych.materialsOn() && has(P.psychBookingSelf), 'care', 'heart', '/care/materials'),
        // Опитування eNPS: пункт є, лише поки мене питають.
        it(!!this.engagement.survey(), 'mySurvey', 'clipboard-check', '/me/survey'),
        it(this.offboarding.intentOn(), 'leaveIntent', 'shield', '/me/leave-intent'),
        it(off && this.offboarding.hasMyExit() && has(P.offboardingMyExit), 'myExit', 'door-open', '/my-exit'),
      ),
      g('recruiting',
        it(has(P.requisitionRead), 'requisitions', 'file-pen', '/recruiting/requisitions'),
        it(has(P.vacancyRead), 'vacancies', 'briefcase', '/recruiting/vacancies'),
        it(has(P.candidateRead), 'candidates', 'users', '/recruiting/candidates'),
        it(this.interviews.moduleOn() && has(P.candidateRead), 'interviews', 'calendar', '/recruiting/interviews'),
        it(has(P.questionnaireRead), 'questionnaires', 'clipboard-check', '/portal/questionnaires'),
        it(has(P.questionnaireSecurity), 'securityQueue', 'shield', '/security/questionnaires'),
      ),
      g('staff',
        it(onb && has(P.onboardingCaseRead), 'onboarding', 'user-plus', '/onboarding'),
        it(off && has(P.offboardingCaseRead), 'offboarding', 'user-minus', '/offboarding'),
        it(this.offboarding.intentOn() && has(P.offboardingIntentRead), 'leaveIntents', 'shield', '/offboarding/intents'),
        it(onb && has(P.onboardingTaskExecute), 'onboardingTasks', 'list-checks', '/onboarding/tasks'),
        it(onb && has(P.onboardingCaseManage), 'caseControl', 'clipboard-check', '/onboarding/control'),
        it(this.onboarding.proposalsOn() && has(P.onboardingTemplatePropose), 'templateProposals', 'layout-template', '/onboarding/template-proposals'),
        // Кадрові події: пункт лише з правом читання журналу й увімкненим тоглом.
        it(this.hrEvents.moduleOn() && has(P.hrEventRead), 'events', 'file-clock', '/hr-events'),
        it(this.control.moduleOn() && has(...CONTROL_PERMISSIONS), 'hrControl', 'timer', '/hr-control'),
        // Військовий облік бачать лише військово-облікові ролі.
        it(has(P.militaryRead), 'military', 'shield', '/military'),
      ),
      g('people',
        it(!this.manager.off() && has(P.managerCabinetRead) && has(P.managerTeamRead), 'staffList', 'users', '/people'),
        it(!this.manager.off() && has(P.managerCabinetRead), 'manager', 'network', '/manager'),
        it(this.hrRequests.moduleOn() && has(P.hrRequestRead), 'hrRequests', 'clipboard-list', '/hr-requests'),
        // Ті самі дозволи, що й у guard маршруту /development; із самим читанням заходів пункт веде одразу на «Заходи».
        it(has(...DEVELOPMENT), 'development', 'graduation', this.developmentLink()),
        // Хто має «Розвиток», бачить команду там вкладкою; окремий пункт — лише решті.
        it(has(P.learningTeamRead) && !has(...DEVELOPMENT), 'teamLearning', 'book-open', '/development/team'),
        it(asm && has(P.assessmentManage), 'assessments', 'star', '/development/assessments'),
        it(asm && has(P.assessmentRead), 'teamAssessments', 'star', '/development/assessments/team'),
        it(this.engagement.enpsOn() && has(P.engagementSurveyManage), 'enpsSurveys', 'chart', '/engagement/surveys'),
        it(this.psych.workspaceOn() && has(P.psychWorkspace), 'psychology', 'heart', '/psych'),
        it(has(P.veteransCaseRead, P.veteransCaseWrite, P.veteransCaseAssign, P.veteransSuggestionHandle, P.veteransPostReview, P.veteransMonitoringManage), 'veterans', 'medal', '/veterans'),
        it(this.telegram.on() && has(P.telegramManage), 'telegramPeople', 'bell', '/telegram/people'),
      ),
      g('analytics',
        it(has(P.candidateRead), 'recruitingAnalytics', 'chart', '/recruiting/analytics'),
        // HR-метрики (R-MET): кожен показник має свій дозвіл, тож пункт — за будь-яким із них.
        it(has(P.hrMetricsRead, P.hrMetricsExits, P.hrMetricsAbsence, P.hrMetricsMilitary), 'hrMetrics', 'chart', '/reports/hr-metrics'),
        // Алерти HR-метрик і реєстр окладів нижче вилки (F-110, F-303).
        it(has(P.hrMetricAlertRead, P.hrMetricAlertPay, P.salaryRead), 'hrAlerts', 'alert', '/reports/hr-metrics/alerts'),
        it(this.payroll.on() && has(P.payrollRead), 'payroll', 'wallet', '/payroll'),
        it(has(P.salaryRead, P.compImport, P.salaryStats), 'salaryRanges', 'wallet', '/compensation/salary-ranges'),
        it(off && has(P.offboardingAnalyticsRead), 'exitAnalytics', 'chart', '/offboarding/analytics'),
        it(this.psych.statsOn() && has(P.psychStatsRead), 'psychStats', 'chart', '/reports/psych-stats'),
      ),
      g('settings',
        it(onb && has(P.onboardingTemplateRead), 'onboardingTemplates', 'layout-template', '/onboarding/templates'),
        it(has(P.orgImport), 'orgImport', 'file-up', '/org/import'),
        it(has(P.processRunManage), 'processes', 'workflow', '/admin/processes'),
        it(has(P.accessAssignmentWrite), 'users', 'users', '/admin/users'),
        // Доступи після переведення (БВ-2): тогл перевіряє сам екран.
        it(this.hrEvents.accessOn() && has(P.accessAssignmentWrite), 'accessChanges', 'workflow', '/hr-events/access'),
        it(has(P.togglesRead), 'toggles', 'toggle', '/admin/toggles'),
        it(has(P.togglesRead), 'settingsValues', 'settings', '/admin/settings'),
        it(has(P.auditReadAll), 'audit', 'file-clock', '/admin/audit'),
        it(has(P.aiAgentClientManage), 'aiAgents', 'bot', '/admin/ai'),
        // Лише коли замість бота працює заглушка (Local, CI).
        it(this.telegram.test(), 'telegramTest', 'bot', '/admin/telegram-test'),
      ),
    ].filter((grp) => grp.items.length > 0);
  });

  readonly items = computed(() => this.groups().flatMap((g) => g.items));

  /** Дії «Створити» за правами користувача. */
  readonly create = computed<CreateAction[]>(() => {
    const P = PERMISSIONS;
    const a = (on: boolean, key: string, icon: UiIconName, link: string): CreateAction[] =>
      on ? [{ key, label: this.i18n.translate(`nav.create.${key}`), icon, link }] : [];
    const has = (p: string) => this.auth.hasPermission(p);
    return [
      a(has(P.candidateWrite), 'candidate', 'user-plus', '/recruiting/candidates/new'),
      a(has(P.requisitionCreate), 'requisition', 'file-pen', '/recruiting/requisitions/new'),
      a(this.hrRequests.moduleOn() && has(P.hrRequestCreate), 'hrRequest', 'clipboard-list', '/hr-requests/new'),
      a(this.onboarding.moduleOn() && has(P.onboardingCaseManage), 'onboarding', 'log-in', '/onboarding/new'),
      a(this.offboarding.moduleOn() && has(P.offboardingCaseManage), 'offboarding', 'user-minus', '/offboarding/new'),
      a(this.hrEvents.moduleOn() && has(P.hrEventHandle), 'hrEvent', 'file-clock', '/hr-events/new'),
    ].flat();
  });

  /** Розділ меню, якому належить адреса (найдовший збіг). */
  sectionOf(path: string): UiNavItem | null {
    path = aliased(path, NAV_ALIASES);
    let best: UiNavItem | null = null;
    for (const i of this.items()) {
      const hit = i.link === '/' ? path === '/' : path === i.link || path.startsWith(`${i.link}/`);
      if (hit && (!best || i.link.length > best.link.length)) best = i;
    }
    return best;
  }

  private hint(key: string): string | undefined {
    const code = GO_KEYS[key];
    return code ? this.i18n.translate('nav.goHint', { key: code.slice(3) }) : undefined;
  }

  private developmentLink(): string {
    const has = (p: string) => this.auth.hasPermission(p);
    if ([PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage].some(has)) return '/development';
    if (has(PERMISSIONS.learningEventsRead)) return '/development/events';
    return has(PERMISSIONS.learningAssignmentManage) ? '/development/assignments' : '/development/lms';
  }
}
