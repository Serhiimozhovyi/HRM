import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';

import { ApplicationDto, HiringCardDto, RecruitingService, ShortlistRankDto, StageDto } from 'api';
import { UiAiBadge, UiButton, UiDrawer, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { MoveDialog } from '../move-dialog';
import { SlaBadge } from '../sla';
import { nextStage } from '../vacancies/board';
import { scoreTone } from '../ai-score';
import { InterviewQuestions } from '../ai/interview-questions';

const silent = () => new HttpContext().set(SILENT_ERRORS, true);

const FIT_TONE = { strong: 'ok', partial: 'warn', weak: 'bad' } as const;


/**
 * Швидка картка найму в бічній панелі: етап і SLA, висновок AI з балом, контакти, останні події й коментарі,
 * дії «Далі», «На етап…», short list. Повна картка відкривається звідси.
 */
@Component({
  selector: 'app-application-peek',
  imports: [RouterLink, TranslocoPipe, UiDrawer, UiButton, UiIcon, UiStatusBadge, UiAiBadge, KyivDatePipe, SlaBadge, MoveDialog, InterviewQuestions],
  template: `
    <ui-drawer [title]="card()?.candidate?.fullName ?? fallbackName() ?? ('peek.loading' | transloco)"
               [subtitle]="card() ? card()!.vacancy.title + ' · ' + card()!.vacancy.departmentName : null"
               [position]="position()" [canPrev]="canPrev()" [canNext]="canNext()"
               [closeLabel]="'peek.close' | transloco" [prevLabel]="'peek.prev' | transloco" [nextLabel]="'peek.next' | transloco"
               (closed)="closed.emit()" (prev)="prev.emit()" (next)="next.emit()">
      <a uiDrawerHead uiButton size="sm" variant="ghost" [routerLink]="['/recruiting/applications', applicationId()]" data-test="peek-full">
        <ui-icon name="maximize" [size]="14" /> {{ 'peek.openFull' | transloco }}
      </a>

      @if (failed() === 'unavailable') {
        <p class="ui-mute" data-test="peek-unavailable">{{ 'peek.unavailable' | transloco }}</p>
      } @else if (failed() === 'error') {
        <p class="ui-mute" data-test="peek-error">{{ 'peek.error' | transloco }}</p>
        <button uiButton size="sm" type="button" (click)="load()" data-test="peek-retry">{{ 'peek.retry' | transloco }}</button>
      } @else if (card(); as c) {
        <div class="badges">
          <ui-status-badge [tone]="c.application.status === 'active' ? 'accent' : c.application.status === 'hired' ? 'ok' : 'neutral'" data-test="peek-stage">
            {{ c.application.stageName }}
          </ui-status-badge>
          <app-sla-badge [slaDueAt]="c.application.slaDueAt" [isOverdue]="c.application.isOverdue" [status]="c.application.status" [showOk]="true" />
          @if (c.application.daysOnStage !== null && c.application.daysOnStage !== undefined) {
            <span class="ui-mute ui-mono">{{ 'peek.daysOnStage' | transloco: { days: c.application.daysOnStage } }}</span>
          }
          @if (c.application.shortlisted) {
            <ui-status-badge tone="accent"><ui-icon name="star" [size]="12" /> {{ 'board.shortlist' | transloco }}</ui-status-badge>
          }
        </div>

        <section class="ai" data-test="peek-ai">
          <header>
            <h3><ui-icon name="sparkles" [size]="14" /> {{ 'peek.aiTitle' | transloco }}</h3>
            <ui-ai-badge />
          </header>
          @if (rankEntry(); as r) {
            <div class="score-row">
              <span class="score ui-mono" [class]="'t-' + tone(r.score)" data-test="peek-score">{{ r.score }}</span>
              <span class="ui-mute">/ 100</span>
              <ui-status-badge [tone]="fitTone(r)">{{ 'ai.fit.' + r.fit | transloco }}</ui-status-badge>
              @if (r.decision === 'rejected') { <ui-status-badge tone="neutral">{{ 'ai.shortlist.disagreed' | transloco }}</ui-status-badge> }
            </div>
            <div class="bar" aria-hidden="true"><span [style.width.%]="r.score"></span></div>
            @if (r.explanation) { <p class="expl" data-test="peek-explanation">{{ r.explanation }}</p> }
            <div class="cols">
              <div><h4>{{ 'ai.shortlist.strengths' | transloco }}</h4>
                <ul>@for (x of r.strengths; track $index) { <li>{{ x }}</li> } @empty { <li class="ui-mute">—</li> }</ul></div>
              <div><h4>{{ 'ai.shortlist.gaps' | transloco }}</h4>
                <ul>@for (x of r.gaps; track $index) { <li>{{ x }}</li> } @empty { <li class="ui-mute">—</li> }</ul></div>
            </div>
          } @else if (aiState() === 'error') {
            <p class="ui-mute" data-test="peek-ai-error">{{ 'peek.aiUnavailable' | transloco }}</p>
          } @else if (c.application.status === 'active') {
            <p class="ui-mute" data-test="peek-no-ai">{{ 'peek.noAi' | transloco }}</p>
            <a uiButton size="sm" [routerLink]="['/recruiting/vacancies', c.vacancy.id]" [queryParams]="{ tab: 'shortlist' }" data-test="peek-run-ai">
              <ui-icon name="sparkles" [size]="14" /> {{ 'peek.runAi' | transloco }}
            </a>
          } @else {
            <p class="ui-mute">{{ 'peek.noAiClosed' | transloco }}</p>
          }
        </section>

        <section>
          <h3>{{ 'peek.contacts' | transloco }}</h3>
          <dl>
            <dt>{{ 'candidates.form.email' | transloco }}</dt><dd class="wrap">{{ c.candidate.email || '—' }}</dd>
            <dt>{{ 'candidates.form.phones' | transloco }}</dt><dd class="ui-mono">{{ c.candidate.phones.join(', ') || '—' }}</dd>
            @if (c.candidate.city) { <dt>{{ 'peek.city' | transloco }}</dt><dd>{{ c.candidate.city }}</dd> }
            <dt>{{ 'hiring.recruiter' | transloco }}</dt><dd>{{ c.recruiterName || '—' }}</dd>
          </dl>
        </section>

        @if (comments().length) {
          <section data-test="peek-comments">
            <h3>{{ 'hiring.comments' | transloco }}</h3>
            @for (m of comments(); track m.id) {
              <p class="cm"><span class="ui-mute">{{ m.authorName }}, <span class="ui-mono">{{ m.createdAt | kyivDate: true }}</span></span><br />{{ m.text }}</p>
            }
          </section>
        }

        <section>
          <h3>{{ 'hiring.timeline' | transloco }}</h3>
          <ol class="timeline" data-test="peek-timeline">
            @for (t of recent(); track t.id) {
              <li><span class="ui-mono ui-mute">{{ t.at | kyivDate }}</span> <strong>{{ t.toStageName }}</strong> <span class="ui-mute">{{ t.byName }}</span></li>
            }
          </ol>
          @if (c.stages.length > recent().length) {
            <a [routerLink]="['/recruiting/applications', c.application.id]" class="more">{{ 'peek.allEvents' | transloco: { n: c.stages.length } }}</a>
          }
        </section>
        @if (c.scorecards.length) {
          <p class="ui-mute" data-test="peek-scorecards">{{ 'peek.scorecards' | transloco: { n: c.scorecards.length } }}</p>
        }

        <section data-test="peek-questions">
            <button uiButton size="sm" variant="ghost" type="button" [attr.aria-expanded]="questionsOpen()"
                    (click)="questionsOpen.set(!questionsOpen())" data-test="peek-questions-toggle">
              <ui-icon [name]="questionsOpen() ? 'chevron-up' : 'chevron-down'" [size]="14" /> {{ 'peek.questions' | transloco }}
            </button>
            @if (questionsOpen()) {
              <app-interview-questions [vacancyId]="c.vacancy.id" [applicationId]="c.application.id" />
            }
          </section>
      } @else {
        <div class="skel" aria-hidden="true"><span></span><span></span><span></span></div>
      }

      @if (review()) {
        <ng-container uiDrawerActions>
          @if (activeCard(); as c) {
            @if (canMove) {
              @if (nextOf(c.application.stage); as n) {
                <button uiButton variant="primary" type="button" (click)="moveTo.set(n.code)" data-test="review-next">
                  {{ 'peek.nextTo' | transloco: { stage: n.name } }}
                </button>
              }
              <button uiButton variant="danger" type="button" (click)="moveTo.set('rejected')" data-test="review-reject">{{ 'peek.reject' | transloco }}</button>
            }
          }
          <button uiButton variant="ghost" type="button" [disabled]="moveTo() !== null" (click)="skipped.emit()" data-test="review-skip">{{ 'review.skip' | transloco }}</button>
        </ng-container>
      } @else if (activeCard(); as c) {
          <ng-container uiDrawerActions>
            @if (canMove) {
              @if (nextOf(c.application.stage); as n) {
                <button uiButton variant="primary" type="button" (click)="moveTo.set(n.code)" data-test="peek-next">
                  {{ 'peek.nextTo' | transloco: { stage: n.name } }}
                </button>
              }
              <button uiButton type="button" (click)="moveTo.set('')" data-test="peek-move">{{ 'board.toStage' | transloco }}</button>
              <button uiButton variant="danger" type="button" (click)="moveTo.set('rejected')" data-test="peek-reject">{{ 'peek.reject' | transloco }}</button>
            }
            @if (canShortlist) {
              <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="toggleShortlist(c)" data-test="peek-shortlist">
                {{ (c.application.shortlisted ? 'board.shortlistRemove' : 'board.shortlistAdd') | transloco }}
              </button>
            }
          </ng-container>
      }
    </ui-drawer>

    @if (moveTo() !== null && card(); as c) {
      <app-move-dialog [applicationId]="c.application.id" [candidateName]="c.candidate.fullName" [currentStage]="c.application.stage"
                       [stages]="stages()" [initialStage]="moveTo() || null" [version]="c.application.version"
                       (closed)="moveTo.set(null)" (moved)="onMoved($event)" (failed)="onMoveFailed($event)" />
    }
  `,
  styles: `
    h3 { font-size: 12px; font-weight: 600; color: var(--ui-mute); margin: 0 0 6px; display: flex; align-items: center; gap: 6px; text-transform: uppercase; letter-spacing: 0.02em; }
    h4 { font-size: 11px; font-weight: 600; color: var(--ui-mute); margin: 0 0 2px; }
    section { font-size: 13px; }
    .badges { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; font-size: 12px; }
    .ai { border: 1px solid var(--ui-ai-3); background: linear-gradient(180deg, var(--ui-ai-2), var(--ui-bg) 70%); border-radius: var(--ui-r-2); padding: 12px 14px; display: flex; flex-direction: column; gap: 8px; }
    .ai header { display: flex; align-items: center; justify-content: space-between; }
    .ai h3 { color: var(--ui-ai); margin: 0; }
    .score-row { display: flex; align-items: baseline; gap: 8px; }
    .score { font-size: 28px; font-weight: 600; line-height: 1; }
    .t-ok { color: var(--ui-ok); } .t-warn { color: var(--ui-warn); } .t-bad { color: var(--ui-bad); } .t-neutral { color: var(--ui-mute); }
    .bar { height: 4px; background: var(--ui-ai-2); border-radius: 2px; } .bar span { display: block; height: 100%; background: var(--ui-ai); border-radius: 2px; }
    .expl { margin: 0; white-space: pre-line; color: var(--ui-ink-2); }
    .cols { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; } ul { margin: 0; padding-left: 18px; }
    dl { display: grid; grid-template-columns: 140px 1fr; gap: 4px 12px; margin: 0; } dt { color: var(--ui-mute); } dd { margin: 0; }
    .wrap { overflow-wrap: anywhere; }
    .cm { margin: 0 0 8px; white-space: pre-line; }
    .timeline { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; }
    .timeline li { display: flex; gap: 8px; align-items: baseline; flex-wrap: wrap; }
    .more { font-size: 12px; }
    .skel { display: flex; flex-direction: column; gap: 10px; } .skel span { height: 64px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ApplicationPeek {
  readonly applicationId = input.required<string>();
  /** Рядок рейтингу AI, якщо його вже завантажила сторінка вакансії; інакше панель сама читає останній short list вакансії. */
  readonly rank = input<ShortlistRankDto | null | undefined>(undefined);
  readonly stages = input<StageDto[]>([]);
  /** Сторінка не змогла прочитати рейтинг (не 404): «оцінка недоступна» замість «ще не оцінено». */
  readonly rankError = input(false);
  /** Ім'я зі списку — показуємо в заголовку, поки вантажиться картка. */
  readonly fallbackName = input<string | null>(null);
  readonly position = input<string | null>(null);
  readonly canPrev = input(false);
  readonly canNext = input(false);
  readonly closed = output<void>();
  readonly prev = output<void>();
  readonly next = output<void>();
  /** Етап чи short list змінено — список під панеллю перечитується. */
  readonly changed = output<void>();
  /** Сесія розбору (F-008): дії лише «Далі», «Відмова», «Пропустити»; після успіху панель не перечитує найм, а віддає результат сесії. */
  readonly review = input(false);
  readonly reviewed = output<{ applicationId: string; result: 'advanced' | 'rejected' }>();
  readonly skipped = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly auth = inject(AuthService);
  protected readonly canMove = this.auth.hasPermission(PERMISSIONS.applicationMove);
  protected readonly canShortlist = this.auth.hasPermission(PERMISSIONS.shortlistWrite);
  /** Питання до інтерв'ю розгорнуто; при переході J/K лишається розгорнутим і читає набір нового найму. */
  protected readonly questionsOpen = signal(false);

  protected readonly card = signal<HiringCardDto | null>(null);
  /** null — усе гаразд; unavailable — 403/404 (немає доступу чи запис вибув); error — інший збій, можна повторити. */
  protected readonly failed = signal<'unavailable' | 'error' | null>(null);
  /** Стан джерела оцінки AI: ok — є рейтинг, none — ще не оцінено, error — джерело недоступне. */
  protected readonly rankState = signal<'ok' | 'none' | 'error'>('none');
  protected readonly busy = signal(false);
  /** null — діалог закрито; '' — вибір етапу; код — одразу на цей етап. */
  protected readonly moveTo = signal<string | null>(null);
  private readonly ownRank = signal<ShortlistRankDto | null>(null);
  private seq = 0;

  protected readonly activeCard = computed(() => (this.card()?.application.status === 'active' ? this.card() : null));
  /** Стан оцінки з урахуванням рейтингу, який передала сторінка вакансії. */
  protected readonly aiState = computed(() => (this.rank() !== undefined ? (this.rank() ? 'ok' : this.rankError() ? 'error' : 'none') : this.rankState()));
  protected readonly rankEntry = computed(() => (this.rank() !== undefined ? this.rank() : this.ownRank()) ?? null);
  protected readonly recent = computed(() => [...(this.card()?.stages ?? [])].slice(-4).reverse());
  protected readonly comments = computed(() => [...(this.card()?.comments ?? [])].slice(-2).reverse());

  constructor() {
    effect(() => { this.applicationId(); untracked(() => this.load()); });
  }

  load(): void {
    const id = this.applicationId();
    const mine = ++this.seq;
    this.card.set(null);
    this.failed.set(null);
    this.ownRank.set(null);
    this.rankState.set(this.rank() ? 'ok' : 'none');
    this.api.getApplication({ id }, silent()).subscribe({
      next: (c) => {
        if (mine !== this.seq) return;
        this.card.set(c);
        if (this.rank() === undefined) this.loadRank(c.vacancy.id, id, mine);
      },
      error: (e: HttpErrorResponse) => { if (mine === this.seq) this.failed.set(e.status === 403 || e.status === 404 ? 'unavailable' : 'error'); },
    });
  }

  private loadRank(vacancyId: string, applicationId: string, mine: number): void {
    // 404 — AI вимкнено або рейтингу ще немає («ще не оцінено»); інший збій — «оцінка недоступна».
    this.api.getShortlist({ id: vacancyId }, silent()).subscribe({
      next: (s) => {
        if (mine !== this.seq) return;
        const r = s.task.status === 'completed' ? s.ranking.find((x) => x.applicationId === applicationId) ?? null : null;
        this.ownRank.set(r);
        this.rankState.set(r ? 'ok' : 'none');
      },
      error: (e: HttpErrorResponse) => { if (mine === this.seq) this.rankState.set(e.status === 404 ? 'none' : 'error'); },
    });
  }

  protected tone(score: number | string) { return scoreTone(Number(score)); }
  protected fitTone(r: ShortlistRankDto) { return FIT_TONE[r.fit as keyof typeof FIT_TONE] ?? 'neutral'; }
  protected nextOf(code: string) { return nextStage(this.stages(), code); }

  protected toggleShortlist(c: HiringCardDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.setApplicationShortlist({ id: c.application.id, body: { shortlisted: !c.application.shortlisted } }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('board.shortlistSaved')); this.changed.emit(); this.load(); },
      error: () => this.busy.set(false),
    });
  }

  protected onMoved(a: ApplicationDto): void {
    this.moveTo.set(null);
    const queued = a.letter?.requested && a.letter.status === 'queued';
    this.toast.success(this.i18n.translate(queued ? 'peek.letterQueued' : 'move.done'));
    if (this.review()) { this.reviewed.emit({ applicationId: this.applicationId(), result: a.stage === 'rejected' ? 'rejected' : 'advanced' }); return; }
    this.changed.emit();
    this.load();
  }

  /** Конфлікт версії: діалог лишається з введеним, а картка перечитує фактичний етап. */
  protected onMoveFailed(e: HttpErrorResponse): void {
    if (e.status === 409) this.reloadQuietly();
  }

  private reloadQuietly(): void {
    const id = this.applicationId();
    const mine = this.seq;
    this.api.getApplication({ id }, silent()).subscribe({ next: (c) => { if (mine === this.seq) this.card.set(c); }, error: () => undefined });
  }
}
