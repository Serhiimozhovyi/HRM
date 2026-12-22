import { ChangeDetectionStrategy, Component, ElementRef, OnInit, computed, inject, input, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Params, Router } from '@angular/router';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';

import { BoardCardDto, BoardDto, PublicationDto, PublicationTextDto, RecruitingService, ShortlistDto, ShortlistRankDto, StageDto, VacancyDetailDto } from 'api';
import { UiButton, UiFormField, UiIcon, UiPageHeader, UiStatusBadge, UiTab, UiTabs, UiToastService, UiDateInput } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { MoveDialog } from '../move-dialog';
import { ApplyDialog } from './apply-dialog';
import { AI_TYPES, AiAvailability } from '../../../core/ai/ai-availability.service';
import { InterviewQuestions } from '../ai/interview-questions';
import { ShortlistPanel } from '../ai/shortlist-panel';
import { Board, MoveRequest, ShortlistRequest, visibleCards } from './board';
import { OfferRules } from './offer-rules';
import { ApplicationPeek } from '../applications/application-peek';
import { SCORE_THRESHOLDS } from '../ai-score';

const silent = () => new HttpContext().set(SILENT_ERRORS, true);

type Tab = 'board' | 'shortlist' | 'questions' | 'publications';

const todayKyiv = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' }).format(new Date());

@Component({
  selector: 'app-vacancy-page',
  imports: [UiDateInput, UiTabs,
    ReactiveFormsModule, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiIcon, UiStatusBadge,
    HasPermissionDirective, Board, MoveDialog, ApplyDialog, KyivDatePipe, ShortlistPanel, InterviewQuestions, ApplicationPeek, OfferRules,
  ],
  template: `
    @if (detail(); as d) {
      <ui-page-header [title]="d.vacancy.title" [crumbs]="'vacancies.title' | transloco"
                      [subtitle]="d.vacancy.departmentName">
        <ui-status-badge [tone]="d.vacancy.status === 'open' ? 'ok' : 'neutral'">
          {{ 'vacancies.status.' + d.vacancy.status | transloco }}
        </ui-status-badge>
        <span class="ui-mute ui-mono">{{ 'vacancies.hiredOf' | transloco: { hired: d.vacancy.hired, openings: d.vacancy.openings } }}</span>
        @if (d.vacancy.status === 'open') {
          <button *hasPermission="perms.candidateWrite" uiButton variant="primary" type="button" (click)="applying.set(true)" data-test="add-candidate">
            <ui-icon name="plus" /> {{ 'vacancies.addCandidate' | transloco }}
          </button>
        }
      </ui-page-header>
      <app-offer-rules *hasPermission="perms.offerRead" [vacancyId]="id()" />

      <ui-tabs class="tabs" idPrefix="vac" [tabs]="tabs()" [selected]="tab()" [label]="d.vacancy.title" (selectedChange)="pickTab($any($event))" />

      @if (tab() === 'board') {
        <div class="toolbar" data-test="board-toolbar">
          <input type="search" class="find" [value]="find()" (input)="find.set($any($event.target).value)" [placeholder]="'board.find' | transloco" [attr.aria-label]="'board.find' | transloco" data-test="board-find" />
          <label class="only"><input type="checkbox" [checked]="onlyShortlist()" (change)="setFilter({ short: onlyShortlist() ? null : 1 })" data-test="only-shortlist" />
            {{ 'board.onlyShortlist' | transloco }}</label>
          <label class="only">{{ 'board.minScore' | transloco }}
            <select [value]="minScore() ?? ''" (change)="setFilter({ min: $any($event.target).value || null })" data-test="min-score">
              <option value="">{{ 'board.anyScore' | transloco }}</option>
              @for (t of thresholds; track t) { <option [value]="t" [selected]="minScore() === t">{{ 'board.scoreFrom' | transloco: { n: t } }}</option> }
            </select>
          </label>
          <label class="only"><input type="checkbox" [checked]="sortByScore()" (change)="setFilter({ sort: sortByScore() ? null : 'score' })" data-test="sort-score" />
            {{ 'board.sortByScore' | transloco }}</label>
          <span class="ai-note ui-mute" data-test="ai-note">
            @if (rankMap().size) {
              {{ 'board.aiRanked' | transloco: { n: rankMap().size } }}@if (shortlist()?.task?.finishedAt; as at) { · {{ at | kyivDate: true }} }
            } @else if (showShortlist()) {
              {{ 'board.noRanking' | transloco }}
              <button uiButton size="sm" variant="ghost" type="button" (click)="setTab('shortlist')" data-test="go-shortlist">
                <ui-icon name="sparkles" [size]="14" /> {{ 'board.runRanking' | transloco }}
              </button>
            }
          </span>
          <span class="ui-mute hint">{{ (canMove ? 'board.dragHint' : 'board.peekHint') | transloco }}</span>
        </div>
        @if (board(); as b) {
          <app-board [columns]="b.columns" [stages]="stages()" [canMove]="canMove" [canShortlist]="canShortlist" [onlyShortlist]="onlyShortlist()"
                     [ranks]="rankMap()" [minScore]="minScore()" [sortByScore]="sortByScore()" [text]="find()" [rankError]="rankError()" [activeId]="peekId()"
                     (move)="startMove($event)" (shortlist)="toggleShortlist($event)" (open)="openPeek($event.applicationId)" />
        }
      } @else if (tab() === 'shortlist') {
        <app-shortlist-panel [vacancyId]="id()" [stages]="stages()" (changed)="loadBoard(); loadRanking()" />
      } @else if (tab() === 'questions') {
        <app-interview-questions [vacancyId]="id()" />
      } @else {
        <section class="pubs">
          <div class="card">
            <h2>{{ 'publications.text' | transloco }}</h2>
            @if (text(); as t) {
              <pre data-test="pub-text">{{ t.text }}</pre>
              <button uiButton type="button" (click)="copy(t)" data-test="copy-text"><ui-icon name="copy" /> {{ 'publications.copy' | transloco }}</button>
            }
          </div>
          <div class="card">
            <h2>{{ 'publications.list' | transloco }}</h2>
            @if (d.publications.length === 0) {
              <p class="ui-mute">{{ 'publications.empty' | transloco }}</p>
            }
            <ul>
              @for (p of d.publications; track p.id) {
                <li>
                  <strong>{{ p.site }}</strong>
                  <a [href]="p.url" target="_blank" rel="noopener noreferrer">{{ p.url }}</a>
                  <span class="ui-mute ui-mono">{{ p.publishedOn | kyivDate }}</span>
                  <span class="ui-mute">{{ p.byName }}</span>
                </li>
              }
            </ul>
            <form *hasPermission="perms.publicationWrite" [formGroup]="pubForm" (ngSubmit)="addPublication()" novalidate>
              <ui-form-field #s [label]="'publications.site' | transloco" [required]="true">
                <input [id]="s.controlId" formControlName="site" data-test="pub-site" />
              </ui-form-field>
              <ui-form-field #u [label]="'publications.url' | transloco" [required]="true">
                <input [id]="u.controlId" formControlName="url" type="url" data-test="pub-url" />
              </ui-form-field>
              <ui-form-field #dt [label]="'publications.date' | transloco" [required]="true">
                <ui-date-input [inputId]="dt.controlId" formControlName="publishedOn" />
              </ui-form-field>
              <button uiButton variant="primary" type="submit" [disabled]="pubForm.invalid || busy()" data-test="pub-add">
                {{ 'publications.add' | transloco }}
              </button>
            </form>
          </div>
        </section>
      }

      @if (peekId(); as pid) {
        <app-application-peek [applicationId]="pid" [rank]="rankMap().get(pid) ?? null" [rankError]="rankError()" [stages]="stages()"
                              [fallbackName]="peekCard()?.candidateName ?? null" [position]="peekPosition()"
                              [canPrev]="peekIndex() > 0" [canNext]="peekIndex() >= 0 && peekIndex() < order().length - 1"
                              (closed)="closePeek()" (prev)="stepPeek(-1)" (next)="stepPeek(1)" (changed)="loadBoard(); loadDetail()" />
      }
      @if (applying()) {
        <app-apply-dialog [vacancyId]="id()" (closed)="applying.set(false)" (applied)="onApplied()" />
      }
      @if (moving(); as m) {
        <app-move-dialog [applicationId]="m.card.applicationId" [candidateName]="m.card.candidateName"
                         [currentStage]="currentStageOf(m.card)" [stages]="stages()" [initialStage]="m.stage"
                         (closed)="moving.set(null)" (moved)="onMoved()" />
      }
    }
  `,
  styles: `
    .tabs { display: block; margin-bottom: 14px; }
    .find { width: 220px; height: 32px; }
    .toolbar { display: flex; gap: 8px 18px; align-items: center; flex-wrap: wrap; margin-bottom: 10px; }
    .only { display: inline-flex; gap: 6px; align-items: center; font-size: 13px; }
    .only select { font: 13px var(--ui-sans); padding: 3px 6px; border: 1px solid var(--ui-line-2); border-radius: 6px; background: var(--ui-bg); }
    .ai-note { display: inline-flex; gap: 6px; align-items: center; font-size: 12px; }
    .hint { margin-left: auto; font-size: 12px; }
    .pubs { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; align-items: start; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; }
    h2 { font-size: 14px; font-weight: 600; }
    pre { white-space: pre-wrap; font: 12px/1.5 var(--ui-sans); margin: 0; background: var(--ui-bg-2); padding: 10px; border-radius: var(--ui-r); }
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
    li { display: flex; gap: 10px; flex-wrap: wrap; align-items: baseline; }
    form { display: flex; flex-direction: column; gap: 10px; border-top: 1px solid var(--ui-line); padding-top: 12px; }
    button[uiButton] { align-self: flex-start; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VacancyPage implements OnInit {
  readonly id = input.required<string>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly detail = signal<VacancyDetailDto | null>(null);
  protected readonly board = signal<BoardDto | null>(null);
  protected readonly stages = signal<StageDto[]>([]);
  protected readonly text = signal<PublicationTextDto | null>(null);
  protected readonly tab = signal<Tab>('board');
  protected readonly applying = signal(false);
  protected readonly moving = signal<MoveRequest | null>(null);
  protected readonly busy = signal(false);
  private readonly auth = inject(AuthService);
  private readonly ai = inject(AiAvailability);
  protected readonly canMove = this.auth.hasPermission(PERMISSIONS.applicationMove);
  protected readonly canShortlist = this.auth.hasPermission(PERMISSIONS.shortlistWrite);
  /** Пошук на дошці — за іменем, тож лише в пам'яті сторінки, не в адресі. */
  protected readonly find = signal('');
  protected readonly thresholds = SCORE_THRESHOLDS;
  protected readonly shortlist = signal<ShortlistDto | null>(null);
  /** Рейтинг не завантажився з причини, відмінної від «рейтингу немає» (404). */
  protected readonly rankError = signal(false);
  /** Рейтинг AI з останнього завершеного short list вакансії, за applicationId. */
  protected readonly rankMap = computed(() => {
    const s = this.shortlist();
    const m = new Map<string, ShortlistRankDto>();
    if (s?.task.status === 'completed') for (const r of s.ranking) m.set(r.applicationId, r);
    return m as ReadonlyMap<string, ShortlistRankDto>;
  });

  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly host = inject(ElementRef<HTMLElement>);
  private readonly query = toSignal(this.route.queryParamMap, { initialValue: this.route.snapshot.queryParamMap });
  /** Фільтри дошки живуть в адресі: повернення на вкладку картки чи «Назад» лишає їх на місці. */
  protected readonly onlyShortlist = computed(() => this.query().get('short') === '1');
  protected readonly minScore = computed(() => Number(this.query().get('min')) || null);
  protected readonly sortByScore = computed(() => this.query().get('sort') === 'score');
  /** Відкрита швидка картка: `?peek=<applicationId>` (посилання можна передати колезі, «Назад» закриває). */
  protected readonly peekId = computed(() => this.query().get('peek'));
  /** Порядок карток для J/K: колонки зліва направо, у колонці — як на дошці (з фільтрами й сортуванням). */
  protected readonly order = computed(() => (this.board()?.columns ?? []).flatMap((col) =>
    visibleCards(col.cards, this.rankMap(), { onlyShortlist: this.onlyShortlist(), minScore: this.minScore(), sortByScore: this.sortByScore(), text: this.find() })));
  protected readonly peekIndex = computed(() => this.order().findIndex((c) => c.applicationId === this.peekId()));
  protected readonly peekCard = computed<BoardCardDto | null>(() => this.order()[this.peekIndex()] ?? null);
  protected readonly peekPosition = computed(() => {
    const i = this.peekIndex();
    return i < 0 ? null : this.i18n.translate('peek.position', { i: i + 1, n: this.order().length });
  });
  /** Вкладка «AI short list»: тип увімкнено (або лише замок не відкрито — тоді всередині підказка). */
  protected readonly showShortlist = computed(() => this.ai.status(AI_TYPES.shortlist, 'vacancy') !== 'disabled');

  protected readonly pubForm = new FormGroup({
    site: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    url: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
    publishedOn: new FormControl(todayKyiv(), { nonNullable: true, validators: [Validators.required] }),
  });

  /** Колонка, у якій стоїть картка (для виключення поточного етапу з цілей). */
  private readonly stageByCard = computed(() => {
    const map = new Map<string, string>();
    for (const col of this.board()?.columns ?? []) for (const c of col.cards) map.set(c.applicationId, col.stage.code);
    return map;
  });

  ngOnInit(): void {
    this.api.listStages().subscribe((s) => this.stages.set([...s].sort((a, b) => Number(a.sortOrder) - Number(b.sortOrder))));
    this.loadDetail();
    this.loadBoard();
    this.loadRanking();
    const t = this.route.snapshot.queryParamMap.get('tab');
    if (t === 'shortlist' || t === 'questions') this.tab.set(t);
    else if (t === 'publications') this.openPublications();
  }

  protected readonly tabs = computed<UiTab[]>(() => (['board', 'shortlist', 'questions', 'publications'] as const)
    .filter((k) => k !== 'shortlist' || this.showShortlist())
    .map((key) => ({ key, label: this.i18n.translate(`vacancies.tabs.${key}`), count: key === 'publications' ? this.detail()?.publications.length : null })));

  protected pickTab(t: Tab): void {
    if (t === 'publications') this.openPublications();
    else this.setTab(t);
  }

  protected setTab(t: Tab): void {
    this.tab.set(t);
    void this.router.navigate([], { relativeTo: this.route, queryParams: { tab: t === 'board' ? null : t, peek: null }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  /** Рейтинг потрібен лише для балів; без AI чи без рейтингу (404) дошка працює як раніше. */
  protected loadRanking(): void {
    this.api.getShortlist({ id: this.id() }, silent()).subscribe({
      next: (s) => { this.shortlist.set(s); this.rankError.set(false); },
      error: (e: HttpErrorResponse) => { this.shortlist.set(null); this.rankError.set(e.status !== 404); },
    });
  }

  protected setFilter(queryParams: Params): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams, queryParamsHandling: 'merge', replaceUrl: true });
  }

  protected openPeek(applicationId: string): void {
    // Перше відкриття додає запис в історію («Назад» закриває панель), гортання J/K — замінює його.
    const replace = !!this.peekId();
    void this.router.navigate([], { relativeTo: this.route, queryParams: { peek: applicationId }, queryParamsHandling: 'merge', replaceUrl: replace });
  }

  protected stepPeek(delta: number): void {
    const next = this.order()[this.peekIndex() + delta];
    if (next) this.openPeek(next.applicationId);
  }

  protected closePeek(): void {
    const id = this.peekId();
    void this.router.navigate([], { relativeTo: this.route, queryParams: { peek: null }, queryParamsHandling: 'merge', replaceUrl: true }).then(() => {
      // фокус повертається на картку, з якої відкрили (або на ту, до якої догорнули)
      // після того, як пастка фокуса панелі поверне фокус на картку, з якої відкривали
      setTimeout(() => (this.host.nativeElement as HTMLElement).querySelector<HTMLElement>(`[data-app="${id}"]`)?.focus());
    });
  }

  protected currentStageOf(card: BoardCardDto): string { return this.stageByCard().get(card.applicationId) ?? ''; }

  protected loadDetail(): void { this.api.getVacancy({ id: this.id() }).subscribe((d) => this.detail.set(d)); }
  protected loadBoard(): void { this.api.getVacancyBoard({ id: this.id() }).subscribe((b) => this.board.set(b)); }

  protected toggleShortlist(r: ShortlistRequest): void {
    this.api.setApplicationShortlist({ id: r.card.applicationId, body: { shortlisted: r.shortlisted } }).subscribe(() => this.loadBoard());
  }

  protected startMove(r: MoveRequest): void { this.moving.set(r); }

  protected onMoved(): void {
    this.moving.set(null);
    this.toast.success(this.i18n.translate('move.done'));
    this.loadBoard();
    this.loadDetail();
  }

  protected onApplied(): void {
    this.applying.set(false);
    this.toast.success(this.i18n.translate('apply.done'));
    this.loadBoard();
    this.loadDetail();
  }

  protected openPublications(): void {
    this.setTab('publications');
    if (!this.text()) this.api.getPublicationText({ id: this.id() }).subscribe((t) => this.text.set(t));
  }

  protected copy(t: PublicationTextDto): void {
    navigator.clipboard.writeText(t.text).then(
      () => this.toast.success(this.i18n.translate('publications.copied')),
      () => this.toast.error(this.i18n.translate('publications.copyFailed')),
    );
  }

  protected addPublication(): void {
    if (this.pubForm.invalid || this.busy()) return;
    this.busy.set(true);
    const v = this.pubForm.getRawValue();
    this.api.addPublication({ id: this.id(), body: { site: v.site.trim(), url: v.url.trim(), publishedOn: v.publishedOn } }).subscribe({
      next: (p: PublicationDto) => {
        this.busy.set(false);
        this.detail.update((d) => (d ? { ...d, publications: [p, ...d.publications] } : d));
        this.pubForm.patchValue({ site: '', url: '' });
        this.toast.success(this.i18n.translate('publications.added'));
      },
      error: () => this.busy.set(false),
    });
  }
}
