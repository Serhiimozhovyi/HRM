import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiEmptyState, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { RecruiterHome } from './recruiter-home';
import { HomeQueue } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';
import { HrbpHome } from '../home/hrbp-home';
import { HANDLER_PERMISSIONS } from '../hr-requests/hr-requests-common';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';

@Component({
  selector: 'app-dashboard',
  imports: [UiPageHeader, UiEmptyState, UiButton, RouterLink, TranslocoPipe, RecruiterHome, HomeQueue, HrbpHome],
  template: `
    <ui-page-header [title]="'dashboard.welcome' | transloco: { name: auth.user()?.name ?? '' }"
                    [subtitle]="'dashboard.subtitle' | transloco" />
    @if (showRecruiter()) { <app-recruiter-home /> }
    @if (showHrbp()) { <app-hrbp-home /> }
    @if (showCabinet()) { <app-home-queue [config]="managerQueue" /> }
    @if (showHrDecisions()) { <app-home-queue [config]="hrDecisionsQueue" /> }
    @if (showMyRequests()) { <app-home-queue [config]="myRequestsQueue" /> }
    @if (showExits()) { <app-home-queue [config]="exitsQueue" /> }
    @if (has(perms.learningRequestHandle)) { <app-home-queue [config]="learningRequests" /> }
    @if (has(perms.learningRuleManage)) { <app-home-queue [config]="learningRuns" /> }
    @if (has(perms.learningIdpManage)) { <app-home-queue [config]="learningPlans" /> }
    @if (has(perms.veteransSuggestionHandle)) { <app-home-queue [config]="veteranSuggestions" /> }
    @if (has(perms.veteransCaseWrite)) { <app-home-queue [config]="veteranActions" /> }
    @if (has(perms.veteransCaseAssign)) { <app-home-queue [config]="veteranHandover" /> }
    @if (has(perms.veteransPostReview)) { <app-home-queue [config]="veteranPosts" /> }
    @if (showPsych()) { <app-home-queue [config]="psychQueue" /> }
    @if (showMilitary()) { <app-home-queue [config]="militaryQueue" /> }
    @if (showCnb()) { <app-home-queue [config]="cnbQueue" /> }
    @if (showSecurity()) { <app-home-queue [config]="securityQueue" /> }
    @if (showTasks()) { <app-home-queue [config]="tasksQueue" /> }
    @if (features.hasMentees()) { <app-home-queue [config]="mentorQueue" /> }
    @if (showCabinet()) {
      <section class="my-plan" data-test="home-manager">
        <div>
          <h2>{{ 'manager.title' | transloco }}</h2>
          <p>{{ 'dashboard.managerText' | transloco }}</p>
        </div>
        <div class="actions">
          <a uiButton variant="primary" routerLink="/manager" data-test="home-manager-link">{{ 'dashboard.managerOpen' | transloco }}</a>
          <a uiButton routerLink="/manager/inbox" data-test="home-manager-inbox">{{ 'manager.tabs.inbox' | transloco }}@if (inbox.total()) { ({{ inbox.total() }}) }</a>
        </div>
      </section>
    }
    @if (showMyPlan()) {
      <section class="my-plan" data-test="home-my-plan">
        <div>
          <h2>{{ 'onboarding.my.title' | transloco }}</h2>
          <p>{{ 'dashboard.myPlanText' | transloco }}</p>
        </div>
        <div class="actions">
          <a uiButton variant="primary" routerLink="/my" data-test="home-my-plan-link">{{ 'dashboard.myPlanOpen' | transloco }}</a>
          @if (features.hasMentees()) { <a uiButton routerLink="/my/mentees">{{ 'nav.items.myMentees' | transloco }}</a> }
        </div>
      </section>
    } @else if (!showCabinet() && !showRecruiter() && !showPsych() && !showMilitary() && !showCnb() && !showSecurity() && !showTasks() && !showExits() && !showHrbp() && !showHrDecisions() && !showMyRequests() && !showLearning() && !showVeterans()) {
      <ui-empty-state icon="home" [title]="'dashboard.emptyTitle' | transloco" [description]="'dashboard.emptyText' | transloco" />
    }
  `,
  styles: `
    .my-plan { margin-bottom: 12px; display: flex; justify-content: space-between; align-items: center; gap: 24px; background: linear-gradient(135deg, var(--ui-acc-2), var(--ui-bg)); border: 1px solid var(--ui-acc-3); border-radius: var(--ui-r-2); padding: 20px 24px; max-width: 900px; }
    h2 { font-size: 16px; font-weight: 600; margin: 0 0 4px; }
    p { margin: 0; color: var(--ui-ink-2); font-size: 13px; }
    .actions { display: flex; gap: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dashboard {
  protected readonly auth = inject(AuthService);
  protected readonly features = inject(OnboardingFeatures);
  protected readonly inbox = inject(ManagerInbox);
  private readonly manager = inject(ManagerScope);
  /** Картка переходу в «Кабінет керівника»: за дозволом `manager.cabinet.read` і ввімкненим тоглом `manager-cabinet`. */
  protected readonly showCabinet = computed(() => this.auth.hasPermission(PERMISSIONS.managerCabinetRead) && !this.manager.off());
  /** «Мій план» на головній новачка й наставника: за дозволом і тоглом `onboarding.newcomer-cabinet`. */
  /** Робочий день рекрутера: черги SLA / нові відгуки / short list, воронка й вакансії — за дозволом читати кандидатів. */
  protected readonly showRecruiter = computed(() => this.auth.hasPermission(PERMISSIONS.candidateRead) && this.auth.hasPermission(PERMISSIONS.vacancyRead));
  private readonly sources = inject(HomeSources);
  protected readonly managerQueue = this.sources.manager();
  protected readonly psychQueue = this.sources.psychToday();
  protected readonly militaryQueue = this.sources.militaryDeadlines();
  protected readonly cnbQueue = this.sources.cnbAlerts();
  protected readonly securityQueue = this.sources.securityQueue();
  protected readonly tasksQueue = { ...this.sources.myTasks(), off: () => !this.features.moduleOn() };
  protected readonly mentorQueue = this.sources.mentorCheckpoints();
  protected readonly exitsQueue = this.sources.exitsThisWeek();
  /** Навчання (F-108): запити → пакети автопризначень → ІПР на перегляд, кожна черга за своїм правом. */
  protected readonly perms = PERMISSIONS;
  private readonly hrRequests = inject(HrRequestsFeatures);
  constructor() { void this.hrRequests.load(); }
  protected readonly hrDecisionsQueue = this.sources.hrDecisions();
  protected readonly myRequestsQueue = this.sources.myHrRequests();
  /** Рішення по запитах до HR з панелі (F-601): за правом вирішувати чи виконувати; керівник бачить їх у «Чекає мого рішення». */
  protected readonly showHrDecisions = computed(() => this.hrRequests.moduleOn() && !this.showCabinet() && HANDLER_PERMISSIONS.some((p) => this.auth.hasPermission(p)));
  /** «Мої запити» ініціатора (F-602): за правом створювати запити. */
  protected readonly showMyRequests = computed(() => this.hrRequests.moduleOn() && this.auth.hasPermission(PERMISSIONS.hrRequestCreate));
  protected readonly learningRequests = this.sources.learningRequests();
  protected readonly learningRuns = this.sources.learningRuns();
  protected readonly learningPlans = this.sources.learningPlans();
  protected has(p: string): boolean { return this.auth.hasPermission(p); }
  protected readonly showLearning = computed(() => [PERMISSIONS.learningRequestHandle, PERMISSIONS.learningRuleManage, PERMISSIONS.learningIdpManage].some((p) => this.auth.hasPermission(p)));
  /** Ветеранський напрям (F-109): пропозиції, наступні дії, справи до передачі й матеріали — окремі черги за правом. */
  protected readonly veteranSuggestions = this.sources.veteranSuggestions();
  protected readonly veteranActions = this.sources.veteranActions();
  protected readonly veteranHandover = this.sources.veteranHandover();
  protected readonly veteranPosts = this.sources.veteranPosts();
  protected readonly showVeterans = computed(() => [PERMISSIONS.veteransCaseWrite, PERMISSIONS.veteransCaseAssign, PERMISSIONS.veteransSuggestionHandle, PERMISSIONS.veteransPostReview].some((p) => this.auth.hasPermission(p)));
  /** Кадровик: «Звільнення цього тижня» (F-203). */
  protected readonly showExits = computed(() => this.auth.hasPermission(PERMISSIONS.offboardingCaseManage));
  /** HRBP: ризики призначених підрозділів — вакансії, адаптація, плинність (F-102). */
  protected readonly showHrbp = computed(() => this.showCabinet() && this.auth.hasPermission(PERMISSIONS.offboardingAnalyticsRead));
  /** Операційні головні (PR 3): СБ, виконавці адаптації (ІТ, АГВ), наставник. */
  protected readonly showSecurity = computed(() => this.auth.hasPermission(PERMISSIONS.questionnaireSecurity));
  protected readonly showTasks = computed(() => this.auth.hasPermission(PERMISSIONS.onboardingTaskExecute));
  /** Власні черги ролей без окремої головної (F-007): розклад психолога, строки бронювання, алерти HR-метрик. */
  protected readonly showPsych = computed(() => this.auth.hasPermission(PERMISSIONS.psychWorkspace));
  protected readonly showMilitary = computed(() => this.auth.hasPermission(PERMISSIONS.militaryRead));
  protected readonly showCnb = computed(() => this.auth.hasPermission(PERMISSIONS.hrMetricAlertRead) || this.auth.hasPermission(PERMISSIONS.hrMetricAlertPay));
  protected readonly showMyPlan = computed(() => this.auth.hasPermission(PERMISSIONS.onboardingMyPlan) && this.features.cabinetOn());
}
