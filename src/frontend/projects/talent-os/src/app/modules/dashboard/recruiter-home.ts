import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, ElementRef, Injectable, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CandidateFilter, CandidateRowDto, CandidateSearchResult, FacetDto, RecruitingService, StageDto } from 'api';
import { UiButton, UiEmptyState, UiIcon } from 'ui';
import { ApplicationPeek } from '../recruiting/applications/application-peek';
import { SlaBadge } from '../recruiting/sla';
import { ScoreView, scoreTone, scoreView } from '../recruiting/ai-score';
import { ReviewSession, ReviewSummary } from './review-session';

/** Черги робочого дня: кожна плитка — фільтр списку під нею. */
export type QueueKey = 'overdue' | 'received' | 'shortlist' | 'active';
export const QUEUES: readonly QueueKey[] = ['overdue', 'received', 'shortlist', 'active'];
const FIRST_STAGE = 'received';
const QUEUE_LIMIT = 12;
/** Скільки рядків щонайбільше відновлюємо одним запитом після повернення з повної картки. */
const MAX_RESTORE = 100;

export interface HomeMemory { loaded: number; scrollY: number | null; focusId: string | null; focusIndex: number; }

/** Пам'ять головної на час сесії: обсяг завантаженого, прокрутка й рядок — щоб повернення з повної картки нічого не губило. */
@Injectable({ providedIn: 'root' })
export class RecruiterHomeMemory {
  private readonly map = new Map<string, HomeMemory>();
  put(key: string, m: HomeMemory): void { this.map.set(key, m); }
  take(key: string): HomeMemory | null { const m = this.map.get(key) ?? null; this.map.delete(key); return m; }
}

/** Фільтр пошуку кандидатів для черги в межах «мої» / «усі». */
export function queueFilter(q: QueueKey, mine: boolean): CandidateFilter {
  const base: CandidateFilter = { hasActiveApplication: true, applicationStatuses: ['active'], recruiterIds: mine ? ['me'] : null };
  switch (q) {
    case 'overdue': return { ...base, overdue: true };
    case 'received': return { ...base, stages: [FIRST_STAGE] };
    case 'shortlist': return { ...base, shortlisted: true };
    default: return base;
  }
}

const facet = (r: CandidateSearchResult | null, field: string): FacetDto | undefined => r?.facets?.find((f) => f.field === field);
const count = (r: CandidateSearchResult | null, field: string, value: string) =>
  Number(facet(r, field)?.options.find((o) => o.value === value)?.count ?? 0);

/**
 * Головна рекрутера: що горить (SLA), нові відгуки, short list, воронка за етапами й вакансії.
 * Рядок черги відкриває ту саму швидку картку, що й дошка вакансії.
 */
@Component({
  selector: 'app-recruiter-home',
  imports: [RouterLink, TranslocoPipe, UiButton, UiIcon, UiEmptyState, SlaBadge, ApplicationPeek, ReviewSession],
  template: `
    <section class="rh" data-test="home-recruiter" [attr.aria-label]="'recruiterHome.title' | transloco">
      <header class="hd">
        <h2>{{ 'recruiterHome.title' | transloco }}</h2>
        <div class="seg" role="group" [attr.aria-label]="'recruiterHome.scope' | transloco">
          <button type="button" [attr.aria-pressed]="mine()" (click)="setMine(true)" data-test="scope-mine">{{ 'recruiterHome.mine' | transloco }}</button>
          <button type="button" [attr.aria-pressed]="!mine()" (click)="setMine(false)" data-test="scope-all">{{ 'recruiterHome.all' | transloco }}</button>
        </div>
        <a uiButton size="sm" variant="ghost" routerLink="/recruiting/vacancies" class="push">{{ 'recruiterHome.toVacancies' | transloco }} <ui-icon name="arrow-right" [size]="14" /></a>
      </header>

      <div class="tiles">
        @for (q of queues; track q) {
          <button type="button" class="tile" [class.on]="queue() === q" [attr.data-q]="q"
                  [attr.aria-pressed]="queue() === q" (click)="setQueue(q)" [attr.data-test]="'tile-' + q">
            <span class="n ui-mono">{{ tile(q) ?? '—' }}</span>
            <span class="l">{{ 'recruiterHome.queue.' + q | transloco }}</span>
            <span class="d ui-mute">{{ 'recruiterHome.queueHint.' + q | transloco }}</span>
          </button>
        }
      </div>

      <div class="grid">
        <section class="card queue" data-test="queue">
          <h3>{{ 'recruiterHome.queue.' + queue() | transloco }}
            @if (rows().length) { <span class="ui-mute ui-mono">{{ rows().length }}@if (more()) {+}</span> }
            @if (queue() === 'received' && withApp().length && !failure()) {
              <button uiButton size="sm" variant="primary" type="button" class="push" (click)="startReview()" data-test="review-start">{{ 'review.start' | transloco }}</button>
            }
          </h3>
          @if (loading() && !rows().length) {
            <div class="skel" aria-hidden="true"><span></span><span></span><span></span></div>
          } @else if (failure(); as f) {
            <div class="state" role="alert" data-test="queue-failure">
              <p>{{ (f === 'forbidden' ? 'recruiterHome.state.forbidden' : 'recruiterHome.state.error') | transloco }}</p>
              @if (f === 'error') { <button uiButton size="sm" type="button" (click)="retry()" data-test="queue-retry">{{ 'peek.retry' | transloco }}</button> }
            </div>
          } @else {
            <ul>
              @for (r of rows(); track r.id) {
                <li>
                  <button type="button" class="row" [class.active]="r.primaryApplication?.id === peekId()" [attr.data-app]="r.primaryApplication?.id"
                          (click)="open(r)" [disabled]="!r.primaryApplication" aria-haspopup="dialog" data-test="queue-row">
                    <span class="who"><strong>{{ r.fullName }}</strong>
                      <span class="ui-mute">{{ r.primaryApplication?.vacancyTitle }}</span></span>
                    <span class="stg">{{ r.primaryApplication?.stageName }}</span>
                    <span class="ai" data-test="queue-score">
                      @if (aiScore(r); as a) {
                        @switch (a.kind) {
                          @case ('score') {
                            <span [class]="'sc ui-mono t-' + tone(a.score)" [attr.title]="'board.aiScoreTitle' | transloco: { score: a.score }">AI {{ a.score }}</span>
                          }
                          @case ('error') { <span class="ui-mute na">{{ 'peek.aiUnavailable' | transloco }}</span> }
                          @default { <span class="ui-mute na">{{ 'recruiterHome.notScored' | transloco }}</span> }
                        }
                      }
                    </span>
                    <app-sla-badge [slaDueAt]="r.primaryApplication?.slaDueAt" [isOverdue]="r.primaryApplication?.isOverdue ?? false" />
                  </button>
                </li>
              } @empty {
                @if (queue() === defaultQueue) {
                  <ui-empty-state icon="briefcase" [title]="'recruiterHome.state.firstDay' | transloco" data-test="queue-first-day">
                    <a uiButton size="sm" routerLink="/recruiting/vacancies">{{ 'recruiterHome.toVacancies' | transloco }}</a>
                  </ui-empty-state>
                } @else {
                  <ui-empty-state icon="circle-check" [title]="'recruiterHome.state.empty' | transloco" [description]="'recruiterHome.emptyText.' + queue() | transloco" data-test="queue-empty" />
                }
              }
            </ul>
            <div class="foot">
              @if (more()) {
                <button uiButton size="sm" type="button" [disabled]="loading()" (click)="showMore()" data-test="queue-more">{{ 'recruiterHome.showMore' | transloco }}</button>
              }
              <a routerLink="/recruiting/candidates" class="all">{{ 'recruiterHome.allInRegistry' | transloco }}</a>
            </div>
          }
        </section>

        <div class="side">
          <section class="card" data-test="funnel">
            <h3>{{ 'recruiterHome.funnel' | transloco }}</h3>
            @for (f of funnel(); track f.code) {
              <div class="fr">
                <span class="fl">{{ f.name }}</span>
                <span class="fb"><span [style.width.%]="f.pct"></span></span>
                <span class="fn ui-mono">{{ f.count }}</span>
              </div>
            } @empty { <p class="ui-mute">{{ 'recruiterHome.noData' | transloco }}</p> }
          </section>
          <section class="card" data-test="vacancies">
            <h3>{{ 'recruiterHome.vacancies' | transloco }}</h3>
            <ul class="vac">
              @for (v of vacancies(); track v.value) {
                <li>
                  <a [routerLink]="['/recruiting/vacancies', v.value]">{{ v.label }}</a>
                  <span class="ui-mono ui-mute">{{ v.count }}</span>
                  <a class="ai" [routerLink]="['/recruiting/vacancies', v.value]" [queryParams]="{ tab: 'shortlist' }"
                     [attr.aria-label]="('recruiterHome.aiFor' | transloco) + ' ' + v.label" [attr.title]="'recruiterHome.aiFor' | transloco">
                    <ui-icon name="sparkles" [size]="14" /></a>
                </li>
              } @empty { <li class="ui-mute">{{ 'recruiterHome.noData' | transloco }}</li> }
            </ul>
          </section>
        </div>
      </div>
    </section>

    @if (reviewFilter(); as f) {
      <app-review-session [filter]="f" [stages]="stages()" (exited)="endReview($event)" />
    } @else if (peekId(); as pid) {
      <app-application-peek [applicationId]="pid" [stages]="stages()" [fallbackName]="peekRow()?.fullName ?? null" [position]="peekPosition()"
                            [canPrev]="peekIndex() > 0" [canNext]="peekIndex() >= 0 && (peekIndex() < withApp().length - 1 || more())"
                            (closed)="closePeek()" (prev)="step(-1)" (next)="step(1)" (changed)="reload()" />
    }
  `,
  styles: `
    .rh { display: flex; flex-direction: column; gap: 12px; margin-bottom: 16px; }
    .hd { display: flex; align-items: center; gap: 12px; }
    h2 { font-size: 16px; font-weight: 600; margin: 0; }
    h3 { font-size: 13px; font-weight: 600; margin: 0 0 8px; display: flex; gap: 8px; align-items: baseline; }
    .push { margin-left: auto; }
    .seg { display: inline-flex; border: 1px solid var(--ui-line-2); border-radius: 8px; overflow: hidden; }
    .seg button { border: 0; background: var(--ui-bg); padding: 5px 12px; font: 500 12px var(--ui-sans); cursor: pointer; color: var(--ui-mute); }
    .seg button[aria-pressed='true'] { background: var(--ui-acc-2); color: var(--ui-acc); }
    .tiles { display: grid; grid-template-columns: repeat(4, 1fr); gap: 10px; }
    .tile { text-align: left; border: 1px solid var(--ui-line); background: var(--ui-bg); border-radius: var(--ui-r-2); padding: 12px 14px; cursor: pointer;
      display: grid; grid-template-columns: auto 1fr; grid-template-rows: auto auto; column-gap: 12px; align-items: center; }
    .tile:hover { border-color: var(--ui-line-2); box-shadow: var(--ui-shadow-1); }
    .tile.on { border-color: var(--ui-acc); box-shadow: 0 0 0 1px var(--ui-acc); }
    .n { grid-row: span 2; font-size: 26px; font-weight: 600; line-height: 1; }
    [data-q='overdue'] .n { color: var(--ui-bad); } [data-q='shortlist'] .n { color: var(--ui-acc); }
    .l { font-size: 13px; font-weight: 600; } .d { font-size: 11px; }
    .grid { display: grid; grid-template-columns: minmax(0, 1.6fr) minmax(0, 1fr); gap: 12px; align-items: start; }
    .side { display: flex; flex-direction: column; gap: 12px; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 14px; font-size: 13px; }
    ul { list-style: none; margin: 0; padding: 0; }
    .row { width: 100%; display: grid; grid-template-columns: minmax(0, 1fr) 140px 104px auto; gap: 10px; align-items: center; text-align: left; min-height: 48px;
      border: 0; border-bottom: 1px solid var(--ui-line); background: none; padding: 6px 4px; cursor: pointer; font: 13px var(--ui-sans); color: var(--ui-ink); }
    .row:hover, .row.active { background: var(--ui-bg-2); }
    .who { display: flex; flex-direction: column; min-width: 0; } .who > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .stg { font-size: 12px; color: var(--ui-ink-2); }
    .sc { font-size: 11px; font-weight: 600; padding: 1px 6px; border-radius: 999px; border: 1px solid var(--ui-line); }
    .t-ok { color: var(--ui-ok); border-color: var(--ui-ok); background: var(--ui-ok-2); }
    .t-warn { color: var(--ui-warn); border-color: var(--ui-warn); background: var(--ui-warn-2); }
    .t-bad { color: var(--ui-bad); border-color: var(--ui-bad); background: var(--ui-bad-2); }
    .all { font-size: 12px; }
    .foot { display: flex; gap: 12px; align-items: center; margin-top: 8px; }
    .state { padding: 16px 4px; display: flex; flex-direction: column; gap: 8px; align-items: flex-start; }
    .state p { margin: 0; }
    .na { font-size: 11px; white-space: nowrap; }
    .fr { display: grid; grid-template-columns: 130px 1fr 36px; gap: 8px; align-items: center; margin-bottom: 6px; font-size: 12px; }
    .fl { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .fb { height: 8px; background: var(--ui-bg-2); border-radius: 4px; } .fb span { display: block; height: 100%; min-width: 2px; background: var(--ui-acc); border-radius: 4px; }
    .fn { text-align: right; }
    .vac li { display: grid; grid-template-columns: 1fr auto 28px; gap: 8px; align-items: center; padding: 4px 0; border-bottom: 1px solid var(--ui-line); }
    .vac .ai { color: var(--ui-ai); display: grid; place-items: center; height: 28px; border-radius: 6px; } .vac .ai:hover { background: var(--ui-ai-2); }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 40px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RecruiterHome implements OnInit, OnDestroy {
  private readonly api = inject(RecruitingService);
  private readonly i18n = inject(TranslocoService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly memory = inject(RecruiterHomeMemory);
  private readonly host = inject(ElementRef<HTMLElement>);

  protected readonly queues = QUEUES;
  protected readonly defaultQueue: QueueKey = 'overdue';
  protected readonly mine = signal(true);
  protected readonly queue = signal<QueueKey>('overdue');
  protected readonly summary = signal<CandidateSearchResult | null>(null);
  protected readonly shortlistTotal = signal<number | null>(null);
  protected readonly rows = signal<CandidateRowDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly more = computed(() => this.cursor() !== null);
  protected readonly loading = signal(true);
  protected readonly failure = signal<'error' | 'forbidden' | null>(null);
  protected readonly stages = signal<StageDto[]>([]);
  protected readonly peekId = signal<string | null>(null);
  /** Відбір активної сесії розбору (F-008); null — сесії немає. */
  protected readonly reviewFilter = signal<CandidateFilter | null>(null);
  /** Підсумок останньої сесії — для тесту й можливого показу. */
  lastReview: ReviewSummary | null = null;
  /** Окремі лічильники запитів: відповідь для старої області чи старої черги ігнорується. */
  private scopeSeq = 0;
  private queueSeq = 0;

  protected readonly funnel = computed(() => {
    const s = this.summary();
    const opts = facet(s, 'stage')?.options ?? [];
    const order = new Map(this.stages().map((st, i) => [st.code, i]));
    const rows = opts.map((o) => ({ code: o.value, name: o.label, count: Number(o.count) }))
      .sort((a, b) => (order.get(a.code) ?? 99) - (order.get(b.code) ?? 99));
    const max = Math.max(1, ...rows.map((r) => r.count));
    return rows.map((r) => ({ ...r, pct: (r.count / max) * 100 }));
  });
  protected readonly vacancies = computed(() => (facet(this.summary(), 'vacancy')?.options ?? []).slice(0, 8));
  protected readonly withApp = computed(() => this.rows().filter((r) => !!r.primaryApplication));
  protected readonly peekIndex = computed(() => this.withApp().findIndex((r) => r.primaryApplication!.id === this.peekId()));
  protected readonly peekRow = computed(() => this.withApp()[this.peekIndex()] ?? null);
  protected readonly peekPosition = computed(() => {
    const i = this.peekIndex();
    if (i < 0) return null;
    const n = this.withApp().length;
    return this.i18n.translate('peek.position', { i: i + 1, n: this.more() ? `${n}+` : n });
  });

  ngOnInit(): void {
    const qp = this.route.snapshot.queryParamMap;
    const q = qp.get('q') as QueueKey | null;
    if (q && QUEUES.includes(q)) this.queue.set(q);
    const scope = qp.get('scope') ?? localStorage.getItem('hrm.recruiterHome.scope');
    this.mine.set(scope !== 'all');
    this.api.listStages().subscribe((s) => this.stages.set([...s].sort((a, b) => Number(a.sortOrder) - Number(b.sortOrder))));
    // Повернення з повної картки: стільки ж рядків, як було завантажено, потім прокрутка й фокус на рядку.
    const saved = this.memory.take(this.memoryKey());
    this.loadSummary();
    this.loadQueue(saved);
  }

  ngOnDestroy(): void {
    const focusId = this.peekId() ?? this.lastFocused;
    const index = this.withApp().findIndex((r) => r.primaryApplication!.id === focusId);
    this.memory.put(this.memoryKey(), { loaded: this.rows().length, scrollY: window.scrollY, focusId, focusIndex: index });
  }

  private lastFocused: string | null = null;
  private memoryKey(): string { return `${this.mine() ? 'mine' : 'all'}|${this.queue()}`; }

  protected tile(q: QueueKey): number | null {
    const s = this.summary();
    if (!s) return null;
    switch (q) {
      case 'overdue': return count(s, 'overdue', 'true');
      case 'received': return count(s, 'stage', FIRST_STAGE);
      case 'shortlist': return this.shortlistTotal();
      default: return s.total === null ? null : Number(s.total);
    }
  }

  protected setMine(v: boolean): void {
    if (this.mine() === v) return;
    this.mine.set(v);
    localStorage.setItem('hrm.recruiterHome.scope', v ? 'mine' : 'all');
    this.syncUrl();
    this.summary.set(null);
    this.shortlistTotal.set(null);
    this.loadSummary();
    this.loadQueue();
  }

  protected setQueue(q: QueueKey): void {
    if (this.queue() === q) return;
    this.queue.set(q);
    this.syncUrl();
    this.loadQueue();
  }

  private syncUrl(): void {
    void this.router.navigate([], { relativeTo: this.route, replaceUrl: true,
      queryParams: { q: this.queue() === this.defaultQueue ? null : this.queue(), scope: this.mine() ? null : 'all' }, queryParamsHandling: 'merge' });
  }

  /** Після дії в панелі: лічильники й поточна черга з тим самим обсягом. */
  reload(): void {
    this.loadSummary();
    this.loadQueue({ loaded: this.rows().length, scrollY: null, focusId: null, focusIndex: -1 });
  }

  protected retry(): void { this.loadQueue(); }

  private loadSummary(): void {
    const mine = this.mine();
    const seq = ++this.scopeSeq;
    this.api.searchCandidates({ body: { q: null, cursor: null, viewId: null, sort: null, limit: 1, include: ['total', 'facets'], filter: queueFilter('active', mine) } })
      .subscribe({ next: (r) => { if (seq === this.scopeSeq) this.summary.set(r); }, error: () => undefined });
    this.api.searchCandidates({ body: { q: null, cursor: null, viewId: null, sort: null, limit: 1, include: ['total'], filter: queueFilter('shortlist', mine) } })
      .subscribe({ next: (r) => { if (seq === this.scopeSeq) this.shortlistTotal.set(r.total === null ? null : Number(r.total)); }, error: () => undefined });
  }

  private request(cursor: string | null, limit: number) {
    return this.api.searchCandidates({ body: {
      q: null, cursor, viewId: null, include: null, limit,
      sort: { field: 'nextDueAt', dir: 'asc' }, filter: queueFilter(this.queue(), this.mine()),
    } });
  }

  private loadQueue(restore?: HomeMemory | null): void {
    const seq = ++this.queueSeq;
    this.loading.set(true);
    this.failure.set(null);
    this.rows.set([]);
    this.cursor.set(null);
    this.peekId.set(null);
    const limit = Math.min(MAX_RESTORE, Math.max(QUEUE_LIMIT, restore?.loaded ?? 0));
    this.request(null, limit).subscribe({
      next: (r) => {
        if (seq !== this.queueSeq) return;
        this.rows.set(r.items);
        this.cursor.set(r.nextCursor ?? null);
        this.loading.set(false);
        if (restore && (restore.scrollY !== null || restore.focusId)) this.restore(restore);
        if (this.focusAfterLoad) this.focusQueueStart();
      },
      error: (e: HttpErrorResponse) => {
        if (seq !== this.queueSeq) return;
        this.loading.set(false);
        this.failure.set(e.status === 403 ? 'forbidden' : 'error');
        if (this.focusAfterLoad) this.focusQueueStart();
      },
    });
  }

  /** «Показати ще»: той самий фільтр і курсор; новий рядок додається один раз, фокус — на першому доданому. */
  protected showMore(focusNew = true): Promise<boolean> {
    const cursor = this.cursor();
    if (!cursor || this.loading()) return Promise.resolve(false);
    const seq = this.queueSeq;
    this.loading.set(true);
    return new Promise((resolve) => {
      this.request(cursor, QUEUE_LIMIT).subscribe({
        next: (r) => {
          if (seq !== this.queueSeq) return resolve(false);
          const have = new Set(this.rows().map((x) => x.id));
          const added = r.items.filter((x) => !have.has(x.id));
          const firstNew = this.rows().length;
          this.rows.update((x) => [...x, ...added]);
          this.cursor.set(r.nextCursor ?? null);
          this.loading.set(false);
          if (focusNew && added.length) setTimeout(() => this.rowEls()[firstNew]?.focus());
          resolve(added.length > 0);
        },
        error: () => { if (seq === this.queueSeq) this.loading.set(false); resolve(false); },
      });
    });
  }

  private rowEls(): HTMLElement[] {
    return [...(this.host.nativeElement as HTMLElement).querySelectorAll<HTMLElement>('[data-test="queue-row"]')];
  }

  private restore(m: HomeMemory): void {
    setTimeout(() => {
      if (m.scrollY !== null) window.scrollTo({ top: m.scrollY });
      const els = this.rowEls();
      const exact = m.focusId ? els.find((e) => e.dataset['app'] === m.focusId) : undefined;
      // Запис вибув із черги — фокус на найближчий доступний рядок.
      const target = exact ?? els[Math.min(Math.max(m.focusIndex, 0), els.length - 1)];
      target?.focus();
    });
  }

  /** Бал AI основного найму: число (і 0) — «AI N», відсутній — «ще не оцінено». Рядок без найму — без позначки. */
  protected aiScore(r: CandidateRowDto): ScoreView | null {
    return r.primaryApplication ? scoreView(r.primaryApplication.aiScore) : null;
  }
  protected tone(s: number) { return scoreTone(s); }

  protected open(r: CandidateRowDto): void {
    if (!r.primaryApplication) return;
    this.lastFocused = r.primaryApplication.id;
    this.peekId.set(r.primaryApplication.id);
  }

  protected step(d: number): void {
    const r = this.withApp()[this.peekIndex() + d];
    if (r) { this.peekId.set(r.primaryApplication!.id); return; }
    // «Наступний» на межі завантаженого: дочитуємо наступну порцію й переходимо, фокус лишається в панелі.
    if (d > 0 && this.more()) {
      const at = this.peekIndex();
      void this.showMore(false).then((ok) => { if (ok) { const n = this.withApp()[at + 1]; if (n) this.peekId.set(n.primaryApplication!.id); } });
    }
  }

  protected startReview(): void {
    this.peekId.set(null);
    this.reviewFilter.set(queueFilter('received', this.mine()));
  }

  /** Вихід із розбору: той самий відбір перечитується, фокус — на кнопці «Розібрати» або заголовку черги. */
  protected endReview(s: ReviewSummary): void {
    this.lastReview = s;
    this.reviewFilter.set(null);
    if (this.queue() !== 'received') this.queue.set('received');
    this.loadSummary();
    this.focusAfterLoad = true;
    this.loadQueue();
  }

  private focusAfterLoad = false;
  private focusQueueStart(): void {
    this.focusAfterLoad = false;
    const host = this.host.nativeElement as HTMLElement;
    setTimeout(() => (host.querySelector<HTMLElement>('[data-test="review-start"]') ?? host.querySelector<HTMLElement>('[data-test="tile-received"]'))?.focus());
  }

  protected closePeek(): void {
    const id = this.peekId();
    this.peekId.set(null);
    setTimeout(() => this.rowEls().find((e) => e.dataset['app'] === id)?.focus());
  }
}
