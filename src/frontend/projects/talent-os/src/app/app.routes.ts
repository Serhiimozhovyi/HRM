import { Routes } from '@angular/router';
import { anyPermissionGuard, authGuard, permissionGuard } from './core/auth/guards';
import { PERMISSIONS } from './core/permissions';
import { Shell } from './layout/shell';

/**
 * Один модуль — одна лінива гілка. Щоб додати модуль: створіть <module>.routes.ts, додайте рядок нижче
 * з permissionGuard і пункт у layout/nav-model.ts (див. src/frontend/CLAUDE.md).
 */
export const routes: Routes = [
  {
    path: '',
    component: Shell,
    canActivate: [authGuard],
    children: [
      { path: '', pathMatch: 'full', loadComponent: () => import('./modules/dashboard/dashboard').then((m) => m.Dashboard) },
      // «Вхідні» — лише автентифікація: кожне джерело саме перевіряє дозволи й область.
      { path: 'manager/inbox', loadComponent: () => import('./modules/manager/manager-inbox').then((m) => m.ManagerInboxPage) },
      {
        path: 'manager',
        canActivate: [permissionGuard(PERMISSIONS.managerCabinetRead)],
        loadChildren: () => import('./modules/manager/manager.routes').then((m) => m.MANAGER_ROUTES),
      },
      {
        path: 'people',
        canActivate: [permissionGuard(PERMISSIONS.managerTeamRead)],
        loadChildren: () => import('./modules/people/people.routes').then((m) => m.PEOPLE_ROUTES),
      },
      {
        path: 'recruiting/requisitions',
        canActivate: [permissionGuard(PERMISSIONS.requisitionRead)],
        loadChildren: () => import('./modules/recruiting/recruiting.routes').then((m) => m.RECRUITING_ROUTES),
      },
      {
        path: 'recruiting/vacancies',
        canActivate: [permissionGuard(PERMISSIONS.vacancyRead)],
        loadChildren: () => import('./modules/recruiting/vacancies/vacancies.routes').then((m) => m.VACANCY_ROUTES),
      },
      {
        path: 'recruiting/candidates',
        canActivate: [permissionGuard(PERMISSIONS.candidateRead)],
        loadChildren: () => import('./modules/recruiting/candidates/candidates.routes').then((m) => m.CANDIDATE_ROUTES),
      },
      {
        path: 'recruiting/analytics',
        canActivate: [permissionGuard(PERMISSIONS.candidateRead)],
        loadComponent: () => import('./modules/recruiting/analytics/recruiting-analytics-page').then((m) => m.RecruitingAnalyticsPage),
      },
      {
        path: 'recruiting/interviews',
        canActivate: [permissionGuard(PERMISSIONS.candidateRead)],
        loadComponent: () => import('./modules/recruiting/interviews/interviews-page').then((m) => m.InterviewsPage),
      },
      {
        path: 'recruiting/stages',
        canActivate: [permissionGuard(PERMISSIONS.settingsWrite)],
        loadComponent: () => import('./modules/recruiting/stages/stage-settings').then((m) => m.StageSettings),
      },
      {
        path: 'recruiting/applications/:id',
        canActivate: [permissionGuard(PERMISSIONS.candidateRead)],
        loadComponent: () => import('./modules/recruiting/applications/hiring-card').then((m) => m.HiringCard),
      },
      {
        // Погоджувач оферу (C&B, HRBP) не має права на картку кандидата — окрема сторінка лише з умовами й кроками.
        path: 'recruiting/offers/:applicationId',
        canActivate: [permissionGuard(PERMISSIONS.offerRead)],
        loadComponent: () => import('./modules/recruiting/applications/offer-page').then((m) => m.OfferPage),
      },
      // Старі адреси зі вже надісланих повідомлень.
      { path: 'onboarding/cases/:id', redirectTo: 'onboarding/:id' },
      { path: 'onboarding/my', redirectTo: 'my' },
      {
        path: 'onboarding',
        canActivate: [anyPermissionGuard(PERMISSIONS.onboardingCaseRead, PERMISSIONS.onboardingTaskExecute, PERMISSIONS.onboardingTemplateRead)],
        loadChildren: () => import('./modules/onboarding/onboarding.routes').then((m) => m.ONBOARDING_ROUTES),
      },
      {
        // Окремо від справ звільнення: звернення читає лише HR-партнер, кадровик їх не бачить.
        path: 'offboarding/intents',
        canActivate: [permissionGuard(PERMISSIONS.offboardingIntentRead)],
        loadComponent: () => import('./modules/onboarding/offboarding/leave-intents').then((m) => m.LeaveIntents),
      },
      // Для кожного працівника: лише автентифікація, вимкнену функцію сторінка пояснює сама.
      { path: 'me/leave-intent', loadComponent: () => import('./modules/onboarding/offboarding/my-leave-intent').then((m) => m.MyLeaveIntent) },
      { path: 'me/survey', loadComponent: () => import('./modules/engagement/my-survey').then((m) => m.MySurvey) },
      {
        path: 'engagement/surveys',
        canActivate: [permissionGuard(PERMISSIONS.engagementSurveyManage)],
        loadComponent: () => import('./modules/engagement/surveys-page').then((m) => m.SurveysPage),
      },
      {
        path: 'offboarding',
        canActivate: [permissionGuard(PERMISSIONS.offboardingCaseRead)],
        loadChildren: () => import('./modules/onboarding/offboarding/offboarding.routes').then((m) => m.OFFBOARDING_ROUTES),
      },
      {
        path: 'my-exit',
        canActivate: [permissionGuard(PERMISSIONS.offboardingMyExit)],
        loadComponent: () => import('./modules/onboarding/offboarding/my-exit').then((m) => m.MyExit),
      },
      {
        path: 'hr-requests',
        canActivate: [permissionGuard(PERMISSIONS.hrRequestRead)],
        loadChildren: () => import('./modules/hr-requests/hr-requests.routes').then((m) => m.HR_REQUEST_ROUTES),
      },
      {
        // Задачі ІТ після переведення: окремий дозвіл, журналу подій ІТ не бачить.
        path: 'hr-events/access',
        canActivate: [permissionGuard(PERMISSIONS.accessAssignmentWrite)],
        loadComponent: () => import('./modules/hr-events/access-changes').then((m) => m.AccessChanges),
      },
      {
        path: 'hr-events',
        canActivate: [permissionGuard(PERMISSIONS.hrEventRead)],
        loadChildren: () => import('./modules/hr-events/hr-events.routes').then((m) => m.HR_EVENT_ROUTES),
      },
      {
        // Кожен маршрут модуля має власний дозвіл (екран, задача, повідомлення керівника).
        path: 'hr-control',
        loadChildren: () => import('./modules/hr-control/hr-control.routes').then((m) => m.HR_CONTROL_ROUTES),
      },
      {
        path: 'military',
        canActivate: [permissionGuard(PERMISSIONS.militaryRead)],
        loadChildren: () => import('./modules/military/military.routes').then((m) => m.MILITARY_ROUTES),
      },
      {
        path: 'admin/processes',
        canActivate: [permissionGuard(PERMISSIONS.processRunManage)],
        loadComponent: () => import('./modules/hr-requests/process-runs').then((m) => m.ProcessRuns),
      },
      {
        path: 'my',
        canActivate: [permissionGuard(PERMISSIONS.onboardingMyPlan)],
        loadChildren: () => import('./modules/onboarding/onboarding.routes').then((m) => m.MY_ONBOARDING_ROUTES),
      },
      {
        path: 'portal/questionnaires',
        canActivate: [permissionGuard(PERMISSIONS.questionnaireRead)],
        loadChildren: () => import('./modules/portal/portal.routes').then((m) => m.PORTAL_ROUTES),
      },
      {
        path: 'security/questionnaires',
        canActivate: [permissionGuard(PERMISSIONS.questionnaireSecurity)],
        loadChildren: () => import('./modules/portal/portal.routes').then((m) => m.SECURITY_ROUTES),
      },
      {
        path: 'care',
        canActivate: [permissionGuard(PERMISSIONS.psychBookingSelf)],
        loadChildren: () => import('./modules/care/care.routes').then((m) => m.CARE_ROUTES),
      },
      {
        path: 'psych',
        canActivate: [permissionGuard(PERMISSIONS.psychWorkspace)],
        loadChildren: () => import('./modules/psych/psych.routes').then((m) => m.PSYCH_ROUTES),
      },
      {
        // Окремо від `development`: керівник має лише результати оцінювань, без черг навчання.
        path: 'development/assessments',
        loadChildren: () => import('./modules/assessments/assessments.routes').then((m) => m.ASSESSMENT_ROUTES),
      },
      {
        // Свої анкети й результати — кожному, хто ввійшов.
        path: 'me/assessments',
        loadComponent: () => import('./modules/assessments/my-assessments').then((m) => m.MyAssessments),
      },
      {
        // Відповідальним за захід може бути будь-хто, без ролі навчання: чужий захід сервер не віддає (404).
        // Факт вносить і відповідальний без ролі навчання: право перевіряє сервер.
        path: 'development/events/:id/fact',
        loadComponent: () => import('./modules/development/event-fact').then((m) => m.EventFact),
      },
      {
        path: 'development/my-events/:id',
        loadComponent: () => import('./modules/development/my-event').then((m) => m.MyTrainingEvent),
      },
      {
        path: 'me/learning',
        canActivate: [permissionGuard(PERMISSIONS.learningSelf)],
        loadComponent: () => import('./modules/development/my-learning').then((m) => m.MyLearning),
      },
      {
        // Свій план розвитку — кожному, хто ввійшов: сервер віддає лише власний.
        path: 'me/idp',
        loadComponent: () => import('./modules/development/idp/my-plan').then((m) => m.MyPlan),
      },
      {
        path: 'development',
        canActivate: [anyPermissionGuard(PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage, PERMISSIONS.learningEventsRead,
          PERMISSIONS.learningTeamRead, PERMISSIONS.learningReserveRead, PERMISSIONS.learningReserveManage,
          PERMISSIONS.learningCatalogRead, PERMISSIONS.learningCatalogManage, PERMISSIONS.learningAssignmentManage, PERMISSIONS.learningLmsImport)],
        loadChildren: () => import('./modules/development/development.routes').then((m) => m.DEVELOPMENT_ROUTES),
      },
      {
        path: 'veterans',
        // Кожна сторінка розділу має ще й власну перевірку (справи, матеріали, моніторинг).
        canActivate: [anyPermissionGuard(PERMISSIONS.veteransCaseRead, PERMISSIONS.veteransCaseWrite, PERMISSIONS.veteransCaseAssign, PERMISSIONS.veteransSuggestionHandle,
          PERMISSIONS.veteransPostReview, PERMISSIONS.veteransMonitoringManage)],
        loadChildren: () => import('./modules/veterans/veterans.routes').then((m) => m.VETERANS_ROUTES),
      },
      {
        // «Ваша загальна винагорода» (БВ-10): C&B переглядає й надсилає.
        path: 'compensation/rewards',
        canActivate: [permissionGuard(PERMISSIONS.salaryRead)],
        loadComponent: () => import('./modules/rewards/rewards-page').then((m) => m.RewardsPage),
      },
      {
        // Моя винагорода: кожному, хто ввійшов; сервер віддає лише власну.
        path: 'me/rewards',
        loadComponent: () => import('./modules/rewards/my-rewards').then((m) => m.MyRewards),
      },
      {
        // Свій Telegram — кожному, хто ввійшов.
        path: 'me/telegram',
        loadComponent: () => import('./modules/telegram/my-telegram').then((m) => m.MyTelegram),
      },
      {
        path: 'telegram/people',
        canActivate: [permissionGuard(PERMISSIONS.telegramManage)],
        loadComponent: () => import('./modules/telegram/telegram-people').then((m) => m.TelegramPeople),
      },
      {
        path: 'admin/telegram-test',
        canActivate: [permissionGuard(PERMISSIONS.telegramTest)],
        loadComponent: () => import('./modules/telegram/telegram-test').then((m) => m.TelegramTest),
      },
      {
        path: 'compensation/salary-ranges',
        canActivate: [anyPermissionGuard(PERMISSIONS.salaryRead, PERMISSIONS.compImport, PERMISSIONS.salaryStats)],
        loadComponent: () => import('./modules/compensation/salary-ranges-page').then((m) => m.SalaryRangesPage),
      },
      {
        path: 'payroll',
        canActivate: [permissionGuard(PERMISSIONS.payrollRead)],
        loadChildren: () => import('./modules/payroll/payroll.routes').then((m) => m.PAYROLL_ROUTES),
      },
      {
        path: 'reports/hr-metrics/alerts',
        canActivate: [anyPermissionGuard(PERMISSIONS.hrMetricAlertRead, PERMISSIONS.hrMetricAlertPay, PERMISSIONS.salaryRead)],
        loadChildren: () => import('./modules/reports/hr-alerts.routes').then((m) => m.HR_ALERTS_ROUTES),
      },
      {
        path: 'reports/hr-metrics',
        pathMatch: 'full',
        canActivate: [anyPermissionGuard(PERMISSIONS.hrMetricsRead, PERMISSIONS.hrMetricsExits, PERMISSIONS.hrMetricsAbsence, PERMISSIONS.hrMetricsMilitary)],
        loadComponent: () => import('./modules/reports/hr-metrics-page').then((m) => m.HrMetricsPage),
      },
      {
        path: 'reports/psych-stats',
        canActivate: [permissionGuard(PERMISSIONS.psychStatsRead)],
        loadComponent: () => import('./modules/psych/stats/psych-stats').then((m) => m.PsychStats),
      },
      {
        path: 'reports/psych-reports', data: { profile: 'hr' },
        canActivate: [permissionGuard(PERMISSIONS.psychStatsRead)],
        loadComponent: () => import('./modules/psych/stats/psych-reports').then((m) => m.PsychReports),
      },
      {
        path: 'org/import',
        canActivate: [permissionGuard(PERMISSIONS.orgImport)],
        loadComponent: () => import('./modules/org/org-import').then((m) => m.OrgImport),
      },
      {
        path: 'org/import/absences',
        canActivate: [permissionGuard(PERMISSIONS.orgImport)],
        loadComponent: () => import('./modules/org/absence-import').then((m) => m.AbsenceImport),
      },
      {
        path: 'org/import/overtime',
        canActivate: [permissionGuard(PERMISSIONS.orgImport)],
        loadComponent: () => import('./modules/org/overtime-import').then((m) => m.OvertimeImport),
      },
      {
        path: 'org/import/dimensions',
        canActivate: [permissionGuard(PERMISSIONS.orgImport)],
        loadComponent: () => import('./modules/org/org-dimensions').then((m) => m.OrgDimensions),
      },
      {
        path: 'admin/users',
        canActivate: [permissionGuard(PERMISSIONS.accessAssignmentWrite)],
        loadComponent: () => import('./modules/admin/users-page').then((m) => m.UsersPage),
      },
      {
        path: 'admin/toggles',
        canActivate: [permissionGuard(PERMISSIONS.togglesRead)],
        loadComponent: () => import('./modules/admin/toggles').then((m) => m.Toggles),
      },
      {
        path: 'admin/settings',
        canActivate: [permissionGuard(PERMISSIONS.togglesRead)],
        loadComponent: () => import('./modules/admin/settings-values').then((m) => m.SettingsValues),
      },
      {
        path: 'admin/audit',
        canActivate: [permissionGuard(PERMISSIONS.auditReadAll)],
        loadComponent: () => import('./modules/admin/audit-log').then((m) => m.AuditLog),
      },
      {
        path: 'admin/ai',
        canActivate: [permissionGuard(PERMISSIONS.aiAgentClientManage)],
        loadComponent: () => import('./modules/admin/ai-agents').then((m) => m.AiAgents),
      },
      { path: 'forbidden', loadComponent: () => import('./modules/forbidden').then((m) => m.Forbidden) },
    ],
  },
  { path: '**', redirectTo: '' },
];
