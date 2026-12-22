import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiEmptyState, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { ManagerInbox, ManagerScope } from '../manager/manager-common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';
import { RecruiterHome } from './recruiter-home';
import { ManagerTop } from './manager-top';
import { RecruitingCompact } from './recruiting-compact';
import { HomeQueue } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';
import { HrbpHome } from '../home/hrbp-home';
import { CnbAdvertQueue } from '../home/cnb-advert-queue';
import { HANDLER_PERMISSIONS } from '../hr-requests/hr-requests-common';
import { HrRequestsFeatures } from '../hr-requests/hr-requests-features';

type HomeRole = 'manager' | 'recruiter' | 'hrAdmin' | 'hrbp' | 'specialist' | 'employee';
type HomeBlock = 'managerTop' | 'managerQueue' | 'recruiterCompact' | 'recruiter' | 'hrbp' | 'exits' | 'tasks' | 'mentor' | 'cabinetCard' | 'myPlan' | 'specialized';

/** Кожен блок є в кожному списку: видимість блоку визначають права, а не роль; роль лише задає порядок. */
export const ROLE_ORDER: Record<HomeRole, readonly HomeBlock[]> = {
  manager: ['managerTop', 'managerQueue', 'recruiterCompact', 'tasks', 'mentor', 'myPlan', 'exits', 'hrbp', 'recruiter', 'cabinetCard', 'specialized'],
  recruiter: ['recruiter', 'managerQueue', 'tasks', 'mentor', 'exits', 'hrbp', 'cabinetCard', 'myPlan', 'managerTop', 'recruiterCompact', 'specialized'],
  hrAdmin: ['managerQueue', 'exits', 'hrbp', 'cabinetCard', 'recruiter', 'tasks', 'mentor', 'myPlan', 'managerTop', 'recruiterCompact', 'specialized'],
  hrbp: ['hrbp', 'managerQueue', 'cabinetCard', 'exits', 'recruiter', 'tasks', 'mentor', 'myPlan', 'managerTop', 'recruiterCompact', 'specialized'],
  /** Спеціалізована робота (психолог, військовий облік, C&B, навчання, ветерани, СБ, запити до HR) — першою. */
  specialist: ['specialized', 'myPlan', 'tasks', 'mentor', 'managerQueue', 'exits', 'hrbp', 'recruiter', 'cabinetCard', 'managerTop', 'recruiterCompact'],
  employee: ['myPlan', 'specialized', 'tasks', 'mentor', 'managerQueue', 'exits', 'hrbp', 'recruiter', 'cabinetCard', 'managerTop', 'recruiterCompact'],
};

@Component({
  selector: 'app-dashboard',
  imports: [UiPageHeader, UiEmptyState, UiButton, RouterLink, TranslocoPipe, RecruiterHome, HomeQueue, HrbpHome, ManagerTop, RecruitingCompact, CnbAdvertQueue],
  template: `
    <ui-page-header [title]="'dashboard.welcome' | transloco: { name: auth.user()?.name ?? '' }"
                    [subtitle]="today" />
    @for (b of order(); track b) {
      @switch (b) {
        @case ('managerTop') { @if (primary() === 'manager') { <app-manager-top /> } }
        @case ('managerQueue') { @if (showCabinet()) { <app-home-queue [config]="managerQueue" /> } }
        @case ('recruiterCompact') { @if (primary() === 'manager' && has(perms.vacancyRead)) { <app-recruiting-compact /> } }
        @case ('recruiter') { @if (showRecruiter() && primary() !== 'manager') { <app-recruiter-home /> } }
        @case ('hrbp') { @if (showHrbp()) { <app-hrbp-home /> } }
        @case ('exits') { @if (showExits()) { <app-home-queue [config]="exitsQueue" /> } }
        @case ('tasks') { @if (showTasks()) { <app-home-queue [config]="tasksQueue" /> } }
        @case ('mentor') { @if (features.hasMentees()) { <app-home-queue [config]="mentorQueue" /> } }
        @case ('cabinetCard') {
          @if (showCabinet() && primary() !== 'manager') {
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
        }
        @case ('specialized') {
      @if (showHrDecisions()) { <app-home-queue [config]="hrDecisionsQueue" /> }
      @if (has(perms.learningRequestHandle)) { <app-home-queue [config]="learningRequests" /> }
      @if (has(perms.learningRuleManage)) { <app-home-queue [config]="learningRuns" /> }
      @if (has(perms.learningIdpManage)) { <app-home-queue [config]="learningPlans" /> }
      @if (has(perms.veteransSuggestionHandle)) { <app-home-queue [config]="veteranSuggestions" /> }
      @if (has(perms.veteransCaseWrite)) { <app-home-queue [config]="veteranActions" /> }
      @if (has(perms.veteransCaseAssign)) { <app-home-queue [config]="veteranHandover" /> }
      @if (has(perms.veteransPostReview)) { <app-home-queue [config]="veteranPosts" /> }
      @if (showPsych()) { <app-home-queue [config]="psychQueue" /> }
      @if (showMilitary()) { <app-home-queue [config]="militaryQueue" /> }
      @if (showCnbAdvert()) { <app-cnb-advert-queue /> }
      @if (showCnb()) { <app-home-queue [config]="cnbQueue" /> }
      @if (showSecurity()) { <app-home-queue [config]="securityQueue" /> }
        }
        @case ('myPlan') {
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
          }
        }
      }
    }
    @if (showMyRequests()) { <app-home-queue [config]="myRequestsQueue" /> }
    @if (!showMyPlan() && !showCabinet() && !showRecruiter() && !showPsych() && !showMilitary() && !showCnb() && !showCnbAdvert() && !showSecurity() && !showTasks() && !showExits() && !showHrbp() && !showHrDecisions() && !showMyRequests() && !showLearning() && !showVeterans()) {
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
  /** «вівторок, 22 грудня» за Києвом. */
  protected readonly today = new Intl.DateTimeFormat('uk-UA', { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'Europe/Kyiv' }).format(new Date());
  protected readonly auth = inject(AuthService);
  protected readonly features = inject(OnboardingFeatures);
  protected readonly inbox = inject(ManagerInbox);
  private readonly manager = inject(ManagerScope);
  /** Картка переходу в «Кабінет керівника»: за дозволом `manager.cabinet.read` і ввімкненим тоглом `manager-cabinet`. */
  protected readonly showCabinet = computed(() => this.auth.hasPermission(PERMISSIONS.managerCabinetRead) && !this.manager.off());
  /**
   * Повний «Робочий день рекрутера» — за читанням кандидатів і вакансій. Керівнику (`primary() === 'manager'`) він свідомо не показується:
   * читання йому видає роль, а власної черги рекрутера в нього немає; замість нього — компактний підбір за власними вакансіями.
   */
  protected readonly showRecruiter = computed(() => this.auth.hasPermission(PERMISSIONS.candidateRead) && this.auth.hasPermission(PERMISSIONS.vacancyRead));
  /**
   * Основна роль за дозволами з /bff/user (S2): визначає порядок блоків головної.
   * Кадровик — право вести кадрові події/справи звільнення; рекрутер — право змінювати кандидатів (керівник лише читає);
   * HRBP — кабінет і аналітика звільнень без прав кадровика; керівник — лише кабінет; фахівець спеціалізованої черги
   * (психолог, військовий облік, C&B, навчання, ветерани, СБ, запити до HR) — її черги першими; решта — працівник.
   */
  protected readonly primary = computed<HomeRole>(() => {
    const p = (c: string) => this.auth.hasPermission(c);
    if (p(PERMISSIONS.hrEventHandle) || p(PERMISSIONS.offboardingCaseManage)) return 'hrAdmin';
    if (p(PERMISSIONS.candidateRead) && p(PERMISSIONS.vacancyRead) && p(PERMISSIONS.candidateWrite)) return 'recruiter';
    if (this.showCabinet() && p(PERMISSIONS.offboardingAnalyticsRead)) return 'hrbp';
    if (this.showCabinet()) return 'manager';
    if (this.showSpecialized()) return 'specialist';
    return 'employee';
  });
  /** Порядок блоків головної для основної ролі; решта черг — після них. */
  protected readonly order = computed(() => ROLE_ORDER[this.primary()]);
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
  /** Рішення по запитах до HR з панелі (F-601) і погодження оферів (C&B, HRBP): за правом вирішувати чи виконувати; керівник бачить їх у «Чекає мого рішення». */
  protected readonly showHrDecisions = computed(() => !this.showCabinet() && ((this.hrRequests.moduleOn() && HANDLER_PERMISSIONS.some((p) => this.auth.hasPermission(p)))
    || this.auth.hasPermission(PERMISSIONS.offerApproveSalary) || this.auth.hasPermission(PERMISSIONS.offerApproveHrbp)));
  /** «Мої запити» ініціатора (F-602): за правом створювати запити. */
  /** Є хоч одна спеціалізована черга (вона ж основна робота для такого користувача). */
  protected readonly showSpecialized = computed(() => this.showHrDecisions() || this.showLearning() || this.showVeterans() || this.showPsych() || this.showMilitary() || this.showCnb() || this.showCnbAdvert() || this.showSecurity());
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
  /**
   * «Заявки без вилки в моїй області» (Q-282, рішення Сергія 2026-12-14): лише C&B — ознака ролі `reports.alert.pay`
   * (є тільки в C&B; `reports.alert.read` мають також HR-адміністратор і HRBP) разом з org.salary.read.
   * Ендпоінт відкритий усім з org.salary.read (керівник найму — свої заявки, HR-адміністратор), але віджет на головній — лише C&B.
   */
  protected readonly showCnbAdvert = computed(() => this.auth.hasPermission(PERMISSIONS.hrMetricAlertPay) && this.auth.hasPermission(PERMISSIONS.orgSalaryRead));
  protected readonly showMyPlan = computed(() => this.auth.hasPermission(PERMISSIONS.onboardingMyPlan) && this.features.cabinetOn());
}
