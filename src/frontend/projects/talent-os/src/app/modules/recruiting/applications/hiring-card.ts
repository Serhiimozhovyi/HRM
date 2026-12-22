import { ChangeDetectionStrategy, Component, Injector, OnInit, afterNextRender, computed, inject, input, signal, viewChild } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Observable } from 'rxjs';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CriterionItem, HiringCardDto, RecruitingService, StageDto } from 'api';
import { UiBadgeTone, UiButton, UiFormField, UiIcon, UiPageHeader, UiStatusBadge, UiTab, UiTabs, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { MoveDialog } from '../move-dialog';
import { SlaBadge } from '../sla';
import { QuestionnaireCard } from '../../portal/questionnaire-card';
import { InterviewQuestions } from '../ai/interview-questions';
import { OnboardingCaseLink } from '../../onboarding/onboarding-case-link';
import { PsychConclusionBlock } from './psych-conclusion-block';
import { FormerEmployeeNote } from '../candidates/former-employee-note';
import { OfferBlock } from './offer-block';
import { ApplicationInterviews } from '../interviews/application-interviews';
import { InterviewsFeatures } from '../interviews/interviews-features';
import { HttpErrorResponse } from '@angular/common/http';

export const CRITERIA = ['professional', 'communication', 'motivation', 'culture'] as const;
const SECTIONS = ['description', 'responsibilities', 'requirements', 'competencies', 'corporateCompetencies', 'conditions', 'jobInstruction'] as const;

export interface RequirementSection { key: string; lines: string[]; }

/** Публічні поля заявки (опис, обов'язки, вимоги, умови) як списки рядків; решту ігноруємо. */
export function requirementSections(fields: unknown): RequirementSection[] {
  if (!fields || typeof fields !== 'object') return [];
  const obj = fields as Record<string, unknown>;
  return SECTIONS.flatMap((key) => {
    const v = obj[key];
    const lines = (Array.isArray(v) ? v : [v]).filter((x): x is string => typeof x === 'string' && x.trim() !== '');
    return lines.length ? [{ key, lines }] : [];
  });
}

/** Карта найму: вимоги вакансії, етапи, оцінки, коментарі, рішення керівника. */
@Component({
  selector: 'app-hiring-card',
  imports: [FormerEmployeeNote, 
    ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiStatusBadge, HasPermissionDirective,
    KyivDatePipe, SlaBadge, MoveDialog, QuestionnaireCard, InterviewQuestions, UiIcon, UiTabs, OnboardingCaseLink, PsychConclusionBlock, OfferBlock, ApplicationInterviews,
  ],
  template: `
    @if (card(); as c) {
      <ui-page-header [title]="c.candidate.fullName" [crumbs]="'hiring.title' | transloco" [subtitle]="c.vacancy.title">
        <ui-status-badge [tone]="statusTone(c.application.status)" data-test="stage-badge">{{ c.application.stageName }}</ui-status-badge>
        <app-sla-badge [slaDueAt]="c.application.slaDueAt" [isOverdue]="c.application.isOverdue" [status]="c.application.status" [showOk]="true" />
        @if (c.application.shortlisted) {
          <ui-status-badge tone="accent" data-test="shortlisted"><ui-icon name="star" [size]="12" /> {{ 'board.shortlist' | transloco }}</ui-status-badge>
        }
        @if (c.application.status === 'active') {
          <button *hasPermission="perms.shortlistWrite" uiButton type="button" (click)="toggleShortlist(c.application.shortlisted ?? false)" data-test="shortlist-toggle">
            {{ (c.application.shortlisted ? 'board.shortlistRemove' : 'board.shortlistAdd') | transloco }}
          </button>
          <button *hasPermission="perms.applicationMove" uiButton variant="primary" type="button" (click)="moving.set(true)" data-test="move">
            {{ 'hiring.move' | transloco }}
          </button>
        }
      </ui-page-header>

      <app-former-employee-note [candidateId]="c.candidate.id" />

      <ui-tabs class="tabs" idPrefix="hc" [tabs]="tabs()" [selected]="tab()" [label]="c.candidate.fullName" (selectedChange)="setTab($event)" />
      <div class="grid">
        <!-- Вкладки сховані, а не знищені: недописана оцінка, коментар чи офер не губляться при перемиканні. -->
        <div class="main">
          <div class="pane" role="tabpanel" id="hc-panel-overview" aria-labelledby="hc-tab-overview" [hidden]="tab() !== 'overview'">
          @if (c.application.status === 'hired') {
            <app-onboarding-case-link [applicationId]="c.application.id" />
          }

          <section class="card">
            <h2>{{ 'hiring.decision' | transloco }}</h2>
            @for (d of c.decisions; track d.id) {
              <p data-test="decision">
                <ui-status-badge [tone]="d.decision === 'approve' ? 'ok' : 'bad'">{{ 'hiring.decisionKind.' + d.decision | transloco }}</ui-status-badge>
                {{ d.byName }}, <span class="ui-mono">{{ d.at | kyivDate: true }}</span>
                @if (d.comment) { <br /><span class="ui-mute">{{ d.comment }}</span> }
              </p>
            } @empty { <p class="ui-mute">{{ 'hiring.noDecision' | transloco }}</p> }
            <form *hasPermission="perms.decisionWrite" [formGroup]="decisionForm" class="stack">
              <ui-form-field #dc [label]="'hiring.decisionComment' | transloco">
                <textarea [id]="dc.controlId" formControlName="comment" rows="2" data-test="decision-comment"></textarea>
              </ui-form-field>
              <div class="row">
                <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="decide('approve')" data-test="approve">{{ 'hiring.approve' | transloco }}</button>
                <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="decide('reject')" data-test="reject">{{ 'hiring.reject' | transloco }}</button>
              </div>
            </form>
          </section>

          <section class="card">
            <h2>{{ 'hiring.comments' | transloco }}</h2>
            @for (m of c.comments; track m.id) {
              <p data-test="comment"><strong>{{ m.authorName }}</strong> <span class="ui-mono ui-mute">{{ m.createdAt | kyivDate: true }}</span><br />{{ m.text }}</p>
            } @empty { <p class="ui-mute">{{ 'hiring.noComments' | transloco }}</p> }
            <form *hasPermission="perms.scorecardWrite" [formGroup]="commentForm" class="stack" (ngSubmit)="addComment()" novalidate>
              <ui-form-field #cc [label]="'hiring.newComment' | transloco">
                <textarea [id]="cc.controlId" formControlName="text" rows="2" data-test="comment-text"></textarea>
              </ui-form-field>
              <div class="row"><button uiButton type="submit" [disabled]="commentForm.invalid || busy()" data-test="comment-add">{{ 'hiring.addComment' | transloco }}</button></div>
            </form>
          </section>
          <section class="card">
            <h2>{{ 'hiring.requirements' | transloco }}</h2>
            @for (s of sections(); track s.key) {
              <div>
                <h3>{{ 'hiring.sections.' + s.key | transloco }}</h3>
                @if (s.lines.length === 1) { <p>{{ s.lines[0] }}</p> } @else {
                  <ul>@for (l of s.lines; track $index) { <li>{{ l }}</li> }</ul>
                }
              </div>
            } @empty { <p class="ui-mute">{{ 'hiring.noRequirements' | transloco }}</p> }
          </section>
          </div>
          <div class="pane" role="tabpanel" id="hc-panel-scores" aria-labelledby="hc-tab-scores" [hidden]="tab() !== 'scores'">
          <section class="card">
            <h2>{{ 'hiring.scorecards' | transloco }}</h2>
            @for (s of c.scorecards; track s.id) {
              <article class="sc" data-test="scorecard">
                <header>
                  <strong>{{ s.authorName }}</strong>
                  <ui-status-badge [tone]="s.recommendation === 'strong_yes' || s.recommendation === 'yes' ? 'ok' : 'bad'">
                    {{ 'hiring.recommendation.' + s.recommendation | transloco }}
                  </ui-status-badge>
                  <span class="ui-mono ui-mute">{{ s.createdAt | kyivDate: true }}</span>
                </header>
                <div class="scores">
                  @for (e of entries(s.scores); track e[0]) {
                    <span class="chip">{{ criterionLabel(e[0]) }}: <b class="ui-mono">{{ e[1] }}</b></span>
                  }
                </div>
                @if (s.comment) { <p>{{ s.comment }}</p> }
              </article>
            } @empty { <p class="ui-mute">{{ 'hiring.noScorecards' | transloco }}</p> }

            <form *hasPermission="perms.scorecardWrite" [formGroup]="scoreForm" class="stack" (ngSubmit)="addScorecard()" novalidate>
              <h3>{{ 'hiring.addScorecard' | transloco }}</h3>
              <div class="criteria">
                @for (k of scoreCriteria(); track k.key) {
                  <ui-form-field #cf [label]="k.label">
                    <select [id]="cf.controlId" [attr.data-test]="'score-' + k.key" (change)="setScore(k.key, $any($event.target).value)">
                      @for (n of [1, 2, 3, 4, 5]; track n) { <option [value]="n" [selected]="(scoreValues()[k.key] ?? '3') === '' + n">{{ n }}</option> }
                    </select>
                  </ui-form-field>
                }
              </div>
              <ui-form-field #rc [label]="'hiring.recommendationLabel' | transloco">
                <select [id]="rc.controlId" formControlName="recommendation" data-test="recommendation">
                  @for (r of recommendations; track r) { <option [value]="r">{{ 'hiring.recommendation.' + r | transloco }}</option> }
                </select>
              </ui-form-field>
              <ui-form-field #sc [label]="'hiring.comment' | transloco">
                <textarea [id]="sc.controlId" formControlName="comment" rows="2" data-test="score-comment"></textarea>
              </ui-form-field>
              <div class="row"><button uiButton variant="primary" type="submit" [disabled]="busy()" data-test="score-add">{{ 'hiring.saveScorecard' | transloco }}</button></div>
            </form>
          </section>

          <app-interview-questions [vacancyId]="c.vacancy.id" [applicationId]="c.application.id" (saved)="loadCriteria()" />
          </div>
          @if (interviewsOn()) {
            <div class="pane" role="tabpanel" id="hc-panel-interviews" aria-labelledby="hc-tab-interviews" [hidden]="tab() !== 'interviews'">
              <app-application-interviews [applicationId]="c.application.id" [candidateName]="c.candidate.fullName"
                                          [active]="c.application.status === 'active'" (count)="interviewCount.set($event)" />
            </div>
          }
          @if (hasChecks()) {
            <div class="pane" role="tabpanel" id="hc-panel-checks" aria-labelledby="hc-tab-checks" [hidden]="tab() !== 'checks'">
            @if (c.psychConclusion; as pc) {
              <app-psych-conclusion-block [applicationId]="c.application.id" [conclusion]="pc"
                                          (updated)="patchPsych($event)" (stale)="load()" />
            }

            <app-questionnaire-card *hasPermission="perms.questionnaireStatus" [applicationId]="c.application.id"
                                    [info]="c.questionnaire" [security]="c.securityConclusion"
                                    [applicationStatus]="c.application.status" (changed)="load()" />
            </div>
          }
          @if (canOffer) {
            <div class="pane" role="tabpanel" id="hc-panel-offer" aria-labelledby="hc-tab-offer" [hidden]="tab() !== 'offer'">
            <app-offer-block *hasPermission="perms.offerRead" [applicationId]="c.application.id" [stage]="c.application.stage" (unavailable)="offerHidden.set(true)" />
            </div>
          }
        </div>
        <aside>
          <section class="card">
            <h2>{{ 'hiring.candidate' | transloco }}</h2>
            <dl>
              <dt>{{ 'candidates.form.fullName' | transloco }}</dt>
              <dd><a [routerLink]="['/recruiting/candidates', c.candidate.id]">{{ c.candidate.fullName }}</a></dd>
              <dt>{{ 'candidates.form.email' | transloco }}</dt><dd>{{ c.candidate.email }}</dd>
              <dt>{{ 'candidates.form.phones' | transloco }}</dt><dd class="ui-mono">{{ c.candidate.phones.join(', ') }}</dd>
              <dt>{{ 'hiring.vacancy' | transloco }}</dt>
              <dd><a [routerLink]="['/recruiting/vacancies', c.vacancy.id]">{{ c.vacancy.title }}</a>, {{ c.vacancy.departmentName }}</dd>
              <dt>{{ 'hiring.recruiter' | transloco }}</dt><dd>{{ c.recruiterName }}</dd>
              @if (c.application.rejectReason) {
                <dt>{{ 'hiring.rejectReason' | transloco }}</dt><dd>{{ c.application.rejectReason }}</dd>
              }
            </dl>
          </section>
          <section class="card">
            <h2>{{ 'hiring.timeline' | transloco }}</h2>
            <ol class="timeline" data-test="timeline">
              @for (t of c.stages; track t.id) {
                <li>
                  <span class="ui-mono when">{{ t.at | kyivDate: true }}</span>
                  <span><strong>{{ t.toStageName }}</strong>
                    @if (t.letterSent) { <span class="chip">{{ 'hiring.letterSent' | transloco }}</span> }
                    <br /><span class="ui-mute">{{ t.byName }}@if (t.comment) {: {{ t.comment }}}</span></span>
                </li>
              }
            </ol>
          </section>
        </aside>
      </div>

      @if (moving()) {
        <app-move-dialog [applicationId]="c.application.id" [candidateName]="c.candidate.fullName"
                         [currentStage]="c.application.stage" [stages]="stages()"
                         (closed)="moving.set(false)" (moved)="onMoved()" (failed)="onMoveFailed($event)" />
      }
    }
  `,
  styles: `
    .tabs { display: block; margin-bottom: 16px; }
    .grid { display: grid; grid-template-columns: minmax(0, 1fr) 320px; gap: 16px; align-items: start; }
    .main { min-width: 0; }
    .pane, aside { display: flex; flex-direction: column; gap: 16px; }
    .pane[hidden] { display: none; }
    aside { min-width: 0; overflow-wrap: anywhere; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; }
    h3 { font-size: 12px; font-weight: 600; color: var(--ui-mute); margin-bottom: 4px; }
    dl { display: grid; grid-template-columns: 92px 1fr; gap: 8px 12px; margin: 0; }
    dt { color: var(--ui-mute); } dd { margin: 0; }
    ul, ol { margin: 0; padding-left: 18px; }
    .timeline { list-style: none; padding: 0; display: flex; flex-direction: column; gap: 10px; }
    .timeline li { display: flex; flex-direction: column; gap: 1px; padding-left: 12px; border-left: 2px solid var(--ui-line-2); }
    .when { font-size: 12px; color: var(--ui-mute); }
    .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; margin-right: 4px; }
    .sc { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; display: flex; flex-direction: column; gap: 6px; }
    .sc header { display: flex; gap: 10px; align-items: center; }
    .scores { display: flex; gap: 6px; flex-wrap: wrap; }
    .stack { display: flex; flex-direction: column; gap: 10px; border-top: 1px solid var(--ui-line); padding-top: 12px; max-width: 640px; }
    .criteria { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 10px; }
    .row { display: flex; gap: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HiringCard implements OnInit {
  readonly id = input.required<string>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly auth = inject(AuthService);

  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly injector = inject(Injector);

  protected readonly perms = PERMISSIONS;
  /** Сервер не віддав офер (тогл чи область): порожньої вкладки не показуємо. */
  protected readonly offerHidden = signal(false);
  protected readonly canOffer = this.auth.hasPermission(PERMISSIONS.offerRead);
  /** «Перевірки»: висновок психолога (лише якщо сервер його віддав) і анкета з висновком СБ. */
  protected readonly hasChecks = computed(() => !!this.card()?.psychConclusion || this.auth.hasPermission(PERMISSIONS.questionnaireStatus));
  private readonly interviews = inject(InterviewsFeatures);
  protected readonly interviewsOn = computed(() => this.interviews.moduleOn() && this.auth.hasPermission(PERMISSIONS.candidateRead));
  protected readonly interviewCount = signal<number | null>(null);
  private readonly wanted = signal(this.route.snapshot.queryParamMap.get('tab') ?? 'overview');
  protected readonly tabs = computed<UiTab[]>(() => [
    { key: 'overview', on: true, count: this.card()?.comments.length },
    { key: 'scores', on: true, count: this.card()?.scorecards.length },
    { key: 'interviews', on: this.interviewsOn(), count: this.interviewCount() },
    { key: 'checks', on: this.hasChecks(), count: null },
    { key: 'offer', on: this.canOffer && !this.offerHidden(), count: null },
  ].filter((t) => t.on).map(({ key, count }) => ({ key, count, label: this.i18n.translate(`hiring.tabs.${key}`) })));
  protected readonly tab = computed(() => (this.tabs().some((t) => t.key === this.wanted()) ? this.wanted() : 'overview'));
  protected readonly criteria = CRITERIA;
  protected readonly recommendations = ['strong_yes', 'yes', 'no', 'strong_no'];
  protected readonly card = signal<HiringCardDto | null>(null);
  protected readonly stages = signal<StageDto[]>([]);
  protected readonly moving = signal(false);
  protected readonly busy = signal(false);
  protected readonly sections = computed(() => requirementSections(this.card()?.requirements));

  /** Критерії оцінки: збереженого набору питань заявки (інакше вакансії), інакше стандартні чотири. */
  private readonly savedCriteria = signal<CriterionItem[]>([]);
  protected readonly scoreValues = signal<Record<string, string>>({});
  protected readonly scoreCriteria = computed<{ key: string; label: string }[]>(() => {
    const saved = this.savedCriteria().filter((x) => x.key);
    return saved.length > 0
      ? saved.map((x) => ({ key: x.key!, label: x.name || x.key! }))
      : CRITERIA.map((k) => ({ key: k, label: this.i18n.translate(`hiring.criteria.${k}`) }));
  });

  protected readonly scoreForm = new FormGroup({
    recommendation: new FormControl('yes', { nonNullable: true }),
    comment: new FormControl('', { nonNullable: true }),
  });
  protected readonly commentForm = new FormGroup({ text: new FormControl('', { nonNullable: true, validators: [Validators.required] }) });
  protected readonly decisionForm = new FormGroup({ comment: new FormControl('', { nonNullable: true }) });

  ngOnInit(): void {
    void this.interviews.load();
    this.load();
    if (this.auth.hasPermission(PERMISSIONS.applicationMove)) {
      this.api.listStages().subscribe((s) => this.stages.set([...s].sort((a, b) => Number(a.sortOrder) - Number(b.sortOrder))));
    }
  }

  protected setTab(tab: string): void {
    this.wanted.set(tab);
    void this.router.navigate([], { relativeTo: this.route, queryParams: { tab: tab === 'overview' ? null : tab }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  protected load(): void {
    this.api.getApplication({ id: this.id() }).subscribe((c) => { this.card.set(c); this.loadCriteria(); });
  }

  protected setScore(key: string, value: string): void { this.scoreValues.update((v) => ({ ...v, [key]: value })); }

  protected loadCriteria(): void {
    const vacancyId = this.card()?.vacancy.id;
    if (!vacancyId) return;
    this.api.getInterviewQuestions({ id: vacancyId, applicationId: this.id() }).subscribe((own) => {
      if (own.set?.criteria.length) { this.savedCriteria.set(own.set.criteria); return; }
      this.api.getInterviewQuestions({ id: vacancyId }).subscribe((v) => this.savedCriteria.set(v.set?.criteria ?? []));
    });
  }

  protected toggleShortlist(current: boolean): void {
    this.run(this.api.setApplicationShortlist({ id: this.id(), body: { shortlisted: !current } }), 'board.shortlistSaved', () => undefined);
  }

  protected statusTone(status: string): UiBadgeTone { return status === 'hired' ? 'ok' : status === 'rejected' ? 'bad' : 'accent'; }
  protected entries(scores: Record<string, number | string>): [string, number | string][] { return Object.entries(scores); }
  protected criterionLabel(code: string): string {
    const saved = this.savedCriteria().find((x) => x.key === code);
    if (saved?.name) return saved.name;
    return (CRITERIA as readonly string[]).includes(code) ? this.i18n.translate(`hiring.criteria.${code}`) : code;
  }

  private run<T>(call: Observable<T>, doneKey: string, after: () => void): void {
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate(doneKey)); after(); this.load(); },
      error: () => this.busy.set(false),
    });
  }

  protected addScorecard(): void {
    const v = this.scoreForm.getRawValue();
    const scores = Object.fromEntries(this.scoreCriteria().map((k) => [k.key, Number(this.scoreValues()[k.key] ?? 3)]));
    this.run(
      this.api.addScorecard({ id: this.id(), body: { stage: null, scores, recommendation: v.recommendation, comment: v.comment.trim() || null } }),
      'hiring.scorecardSaved', () => this.scoreForm.controls.comment.reset(''),
    );
  }

  protected addComment(): void {
    if (this.commentForm.invalid) return;
    this.run(this.api.addApplicationComment({ id: this.id(), body: { text: this.commentForm.controls.text.value.trim() } }),
      'hiring.commentSaved', () => this.commentForm.reset({ text: '' }));
  }

  protected decide(decision: 'approve' | 'reject'): void {
    const comment = this.decisionForm.controls.comment.value.trim();
    if (decision === 'reject' && !comment) {
      this.toast.error(this.i18n.translate('hiring.rejectNeedsComment'));
      return;
    }
    this.run(this.api.decideApplication({ id: this.id(), body: { decision, comment: comment || null } }),
      'hiring.decisionSaved', () => this.decisionForm.reset({ comment: '' }));
  }

  private readonly psychBlock = viewChild(PsychConclusionBlock);

  protected patchPsych(pc: NonNullable<HiringCardDto['psychConclusion']>): void {
    const c = this.card();
    if (c) this.card.set({ ...c, psychConclusion: pc });
  }

  /**
   * 422 psych_responsibility_required: діалог лишається з поясненням, блок висновку перечитується й отримує фокус.
   * Це не ознака нової редакції (редакція могла не змінитись), тож «Є нова редакція» тут не показуємо; її показує сам блок на 409/422 прийняття.
   */
  protected onMoveFailed(e: HttpErrorResponse): void {
    if ((e.error as { code?: string } | null)?.code === 'psych_responsibility_required') {
      this.load();
      this.setTab('checks');
      afterNextRender(() => this.psychBlock()?.focus(), { injector: this.injector });
    }
  }

  protected onMoved(): void {
    this.moving.set(false);
    this.toast.success(this.i18n.translate('move.done'));
    this.load();
  }
}
