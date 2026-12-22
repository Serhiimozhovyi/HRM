import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningMineDto, MyPlanDto, OnboardingService } from 'api';
import { Observable, finalize } from 'rxjs';
import { UiButton, UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { kyivDate, kyivTime } from '../development/kyiv-time';
import { EngagementFeatures } from '../engagement/engagement-common';
import { quiet } from '../manager/manager-common';
import { ACTIVE_CASE } from '../onboarding/common';
import { OnboardingFeatures } from '../onboarding/onboarding-features';

/** Скільки пунктів показувати в кожній картці: решта — на сторінці розділу. */
const TOP = 3;

interface Todo { key: string; title: string; dueOn: string | null; tone: 'bad' | 'warn' | null; state: string | null; link: string }

const byDue = (a: Todo, b: Todo) => (a.dueOn ?? '9999').localeCompare(b.dueOn ?? '9999');

/**
 * «Моє» на головній: план адаптації (день, найближчі задачі й анкети) і навчання (найближчий захід, що прострочено чи закінчується).
 * Картка є лише тоді, коли в ній є зміст; збій або вимкнений розділ головну не ламає.
 */
@Component({
  selector: 'app-my-day',
  imports: [RouterLink, TranslocoPipe, UiButton, UiStatusBadge, KyivDatePipe],
  template: `
    @if (plan(); as p) {
      <section class="card" data-test="home-my-plan">
        <header>
          <div class="grow">
            <h2>{{ 'onboarding.my.title' | transloco }}</h2>
            <p>@if (p.dayNumber !== null) { <span data-test="my-day-number">{{ 'dashboard.my.day' | transloco: { day: p.dayNumber } }}</span> · }{{ 'dashboard.my.progress' | transloco: { done: done(), total: counted().length } }}</p>
          </div>
          <a uiButton routerLink="/my" data-test="home-my-plan-link">{{ 'dashboard.myPlanOpen' | transloco }}</a>
          @if (features.hasMentees()) { <a uiButton routerLink="/my/mentees">{{ 'nav.items.myMentees' | transloco }}</a> }
        </header>
        <div class="bar" aria-hidden="true"><span [style.width.%]="percent()"></span></div>
        <ul>
          @for (t of planTodo(); track t.key) {
            <li><a [routerLink]="t.link" data-test="my-plan-item">{{ t.title }}</a>
              @if (t.tone) { <ui-status-badge [tone]="t.tone">{{ t.state! | transloco }}</ui-status-badge> }
              @if (t.dueOn) { <span class="due">{{ t.dueOn | kyivDate }}</span> }</li>
          } @empty { <li class="ui-mute" data-test="my-plan-clear">{{ 'dashboard.my.planClear' | transloco }}</li> }
        </ul>
      </section>
    }
    @if (showLearning() && learning(); as l) {
      <section class="card" data-test="home-my-learning">
        <header>
          <div class="grow">
            <h2>{{ 'development.mine.title' | transloco }}</h2>
            @if (l.nextEvent; as e) {
              <p data-test="my-learning-next">{{ 'dashboard.my.next' | transloco: { date: date(e.startsAt), time: time(e.startsAt) } }}: <b>{{ e.courseTitle }}</b>@if (e.location) {, {{ e.location }}}</p>
            }
          </div>
          <a uiButton routerLink="/me/learning" data-test="home-my-learning-link">{{ 'dashboard.my.learningOpen' | transloco }}</a>
        </header>
        @if (learningTodo().length) {
          <ul>
            @for (t of learningTodo(); track t.key) {
              <li><a [routerLink]="t.link" data-test="my-learning-item">{{ t.title }}</a>
                @if (t.tone) { <ui-status-badge [tone]="t.tone">{{ t.state! | transloco }}</ui-status-badge> }
                @if (t.dueOn) { <span class="due">{{ t.dueOn | kyivDate }}</span> }</li>
            }
          </ul>
        }
      </section>
    }
    @if (survey(); as s) {
      <section class="card" data-test="home-my-survey">
        <header>
          <div class="grow"><h2>{{ s.title }}</h2><p>{{ 'engagement.my.home' | transloco: { date: (s.endsOn | kyivDate) } }}</p></div>
          <a uiButton variant="primary" routerLink="/me/survey">{{ 'engagement.my.open' | transloco }}</a>
        </header>
      </section>
    }
    @if (nothing()) {
      <section class="card" data-test="my-day-empty">
        <h2>{{ 'dashboard.my.emptyTitle' | transloco }}</h2>
        <p>{{ 'dashboard.my.emptyText' | transloco }}</p>
      </section>
    }
  `,
  styles: `
    :host { display: grid; grid-template-columns: repeat(auto-fit, minmax(420px, 1fr)); gap: 12px; align-items: start; }
    :host:not(:has(.card)) { display: none; }
    :host:has(.card) { margin-bottom: 12px; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 16px; }
    header { display: flex; gap: 8px; align-items: center; }
    .grow { flex: 1; min-width: 0; }
    h2 { font-size: 15px; font-weight: 600; margin: 0 0 2px; }
    p { margin: 0; color: var(--ui-ink-2); font-size: 13px; }
    .bar { height: 4px; border-radius: 2px; background: var(--ui-bg-3); margin: 12px 0 4px; overflow: hidden; }
    .bar span { display: block; height: 100%; background: var(--ui-acc); }
    ul { list-style: none; margin: 8px 0 0; padding: 0; }
    li { display: flex; gap: 8px; align-items: center; padding: 8px 0; border-top: 1px solid var(--ui-line); font-size: 13px; }
    li:first-child { border-top: 0; }
    li a { flex: 1; min-width: 0; color: var(--ui-ink); text-decoration: none; }
    li a:hover { text-decoration: underline; }
    .due { font: 12px var(--ui-mono); color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyDay {
  private readonly onboarding = inject(OnboardingService);
  private readonly development = inject(DevelopmentService);
  protected readonly features = inject(OnboardingFeatures);

  private readonly engagement = inject(EngagementFeatures);
  /** Опитування, на яке ще немає моєї відповіді. */
  protected readonly survey = computed(() => { const s = this.engagement.survey(); return s && !s.answered ? s : null; });

  protected readonly plan = signal<MyPlanDto | null>(null);
  protected readonly learning = signal<LearningMineDto | null>(null);
  /** Головна працівника без інших блоків: коли показати нічого, сказати це словами, а не лишити сторінку порожньою. */
  readonly alone = input(false);
  /** Скільки відповідей ще чекаємо. */
  private readonly waiting = signal(0);
  protected readonly nothing = computed(() => this.alone() && this.waiting() === 0 && !this.survey() && !this.plan() && !this.showLearning());
  protected readonly date = kyivDate;
  protected readonly time = kyivTime;

  /** Скасоване й «не потрібно» у прогрес не входить. */
  protected readonly counted = computed(() => (this.plan()?.tasks ?? []).filter((t) => !['cancelled', 'not_needed', 'rejected'].includes(t.status)));
  protected readonly done = computed(() => this.counted().filter((t) => t.status === 'done').length);
  protected readonly percent = computed(() => (this.counted().length ? Math.round((this.done() * 100) / this.counted().length) : 0));

  /** Найближче за строком: відкриті задачі й незаповнені анкети. */
  protected readonly planTodo = computed<Todo[]>(() => {
    const p = this.plan();
    if (!p) return [];
    return [
      ...p.tasks.filter((t) => t.status === 'open').map((t): Todo => ({ key: t.taskId, title: t.title, dueOn: t.dueDate, tone: t.overdue ? 'bad' : null, state: 'onboarding.overdue', link: '/my' })),
      ...(p.paperMode ? [] : p.forms.filter((f) => !f.submitted).map((f): Todo => ({ key: f.checkpointId + f.formCode, title: f.title, dueOn: f.dueDate, tone: null, state: null, link: '/my' }))),
    ].sort(byDue).slice(0, TOP);
  });

  /** Обов'язкове, що прострочено, бракує чи скоро закінчується, і призначені курси зі строком. */
  protected readonly learningTodo = computed<Todo[]>(() => {
    const l = this.learning();
    if (!l) return [];
    const types = l.mandatoryTypes.filter((t) => t.state !== 'valid' && !t.nextEventAt).map((t): Todo => ({
      key: t.courseId, title: t.courseTitle, dueOn: t.validUntil, tone: t.state === 'expired' ? 'bad' : 'warn', state: `development.mine.st.${t.state}`, link: '/me/learning',
    }));
    const courses = l.mandatory.filter((a) => a.status !== 'completed' && a.status !== 'cancelled').map((a): Todo => ({
      key: a.id, title: a.courseTitle, dueOn: a.dueOn, tone: a.displayStatus === 'overdue' ? 'bad' : null, state: `development.mine.ast.${a.displayStatus}`, link: '/me/learning',
    }));
    const rank = (t: Todo) => (t.tone === 'bad' ? 0 : t.tone === 'warn' ? 1 : 2);
    return [...types, ...courses].sort((a, b) => rank(a) - rank(b) || byDue(a, b)).slice(0, TOP);
  });
  protected readonly showLearning = computed(() => !!this.learning()?.nextEvent || this.learningTodo().length > 0);

  constructor() {
    const auth = inject(AuthService);
    void this.engagement.load();
    if (auth.hasPermission(PERMISSIONS.onboardingMyPlan)) {
      this.track(this.onboarding.getMyOnboardingPlan({}, quiet())).subscribe({ next: (p) => { if (p.hasPlan && ACTIVE_CASE.includes(p.status ?? '')) this.plan.set(p); }, error: () => undefined });
    }
    if (auth.hasPermission(PERMISSIONS.learningSelf)) {
      this.track(this.development.getMyLearning(undefined, quiet())).subscribe({ next: (l) => { if (l.linked) this.learning.set(l); }, error: () => undefined });
    }
  }

  private track<T>(call: Observable<T>): Observable<T> {
    this.waiting.update((n) => n + 1);
    return call.pipe(finalize(() => this.waiting.update((n) => n - 1)));
  }
}
