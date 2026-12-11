import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CandidateFilter, CandidateRowDto, CandidateSearchResult, FacetDto, RecruitingService, StageDto } from 'api';
import { UiButton, UiEmptyState, UiIcon } from 'ui';
import { ApplicationPeek } from '../recruiting/applications/application-peek';
import { SlaBadge } from '../recruiting/sla';
import { scoreTone } from '../recruiting/ai-score';

/** Черги робочого дня: кожна плитка — фільтр списку під нею. */
export type QueueKey = 'overdue' | 'received' | 'shortlist' | 'active';
export const QUEUES: readonly QueueKey[] = ['overdue', 'received', 'shortlist', 'active'];
const FIRST_STAGE = 'received';
const QUEUE_LIMIT = 12;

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
  imports: [RouterLink, TranslocoPipe, UiButton, UiIcon, UiEmptyState, SlaBadge, ApplicationPeek],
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
          </h3>
          @if (loading()) {
            <div class="skel" aria-hidden="true"><span></span><span></span><span></span></div>
          } @else {
            <ul>
              @for (r of rows(); track r.id) {
                <li>
                  <button type="button" class="row" [class.active]="r.primaryApplication?.id === peekId()" [attr.data-app]="r.primaryApplication?.id"
                          (click)="open(r)" [disabled]="!r.primaryApplication" aria-haspopup="dialog" data-test="queue-row">
                    <span class="who"><strong>{{ r.fullName }}</strong>
                      <span class="ui-mute">{{ r.primaryApplication?.vacancyTitle }}</span></span>
                    <span class="stg">{{ r.primaryApplication?.stageName }}</span>
                    <span class="ai">@if (aiScore(r); as sc) { <span class="sc ui-mono" [class]="'sc ui-mono t-' + tone(sc)" [attr.title]="'board.aiScoreTitle' | transloco: { score: sc }" data-test="queue-score">AI {{ sc }}</span> }</span>
                    <app-sla-badge [slaDueAt]="r.primaryApplication?.slaDueAt" [isOverdue]="r.primaryApplication?.isOverdue ?? false" />
                  </button>
                </li>
              } @empty {
                <ui-empty-state icon="circle-check" [title]="'recruiterHome.emptyTitle' | transloco" [description]="'recruiterHome.emptyText.' + queue() | transloco" />
              }
            </ul>
            @if (more()) {
              <a routerLink="/recruiting/candidates" class="all">{{ 'recruiterHome.allInRegistry' | transloco }}</a>
            }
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

    @if (peekId(); as pid) {
      <app-application-peek [applicationId]="pid" [stages]="stages()" [fallbackName]="peekRow()?.fullName ?? null" [position]="peekPosition()"
                            [canPrev]="peekIndex() > 0" [canNext]="peekIndex() >= 0 && peekIndex() < withApp().length - 1"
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
    .row { width: 100%; display: grid; grid-template-columns: minmax(0, 1fr) 140px 56px auto; gap: 10px; align-items: center; text-align: left; min-height: 48px;
      border: 0; border-bottom: 1px solid var(--ui-line); background: none; padding: 6px 4px; cursor: pointer; font: 13px var(--ui-sans); color: var(--ui-ink); }
    .row:hover, .row.active { background: var(--ui-bg-2); }
    .who { display: flex; flex-direction: column; min-width: 0; } .who > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .stg { font-size: 12px; color: var(--ui-ink-2); }
    .sc { font-size: 11px; font-weight: 600; padding: 1px 6px; border-radius: 999px; border: 1px solid var(--ui-line); }
    .t-ok { color: var(--ui-ok); border-color: var(--ui-ok); background: var(--ui-ok-2); }
    .t-warn { color: var(--ui-warn); border-color: var(--ui-warn); background: var(--ui-warn-2); }
    .t-bad { color: var(--ui-bad); border-color: var(--ui-bad); background: var(--ui-bad-2); }
    .all { display: inline-block; margin-top: 8px; font-size: 12px; }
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
export class RecruiterHome implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly i18n = inject(TranslocoService);

  protected readonly queues = QUEUES;
  protected readonly mine = signal(localStorage.getItem('hrm.recruiterHome.mine') !== '0');
  protected readonly queue = signal<QueueKey>('overdue');
  protected readonly summary = signal<CandidateSearchResult | null>(null);
  protected readonly shortlistTotal = signal<number | null>(null);
  protected readonly rows = signal<CandidateRowDto[]>([]);
  protected readonly more = signal(false);
  protected readonly loading = signal(true);
  protected readonly stages = signal<StageDto[]>([]);
  protected readonly peekId = signal<string | null>(null);
  private seq = 0;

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
    return i < 0 ? null : this.i18n.translate('peek.position', { i: i + 1, n: this.withApp().length });
  });

  ngOnInit(): void {
    this.api.listStages().subscribe((s) => this.stages.set([...s].sort((a, b) => Number(a.sortOrder) - Number(b.sortOrder))));
    this.reload();
  }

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
    this.mine.set(v);
    localStorage.setItem('hrm.recruiterHome.mine', v ? '1' : '0');
    this.reload();
  }

  protected setQueue(q: QueueKey): void {
    this.queue.set(q);
    this.loadQueue();
  }

  reload(): void {
    const mine = this.mine();
    this.api.searchCandidates({ body: { q: null, cursor: null, viewId: null, sort: null, limit: 1, include: ['total', 'facets'], filter: queueFilter('active', mine) } })
      .subscribe((r) => this.summary.set(r));
    this.api.searchCandidates({ body: { q: null, cursor: null, viewId: null, sort: null, limit: 1, include: ['total'], filter: queueFilter('shortlist', mine) } })
      .subscribe((r) => this.shortlistTotal.set(r.total === null ? null : Number(r.total)));
    this.loadQueue();
  }

  private loadQueue(): void {
    const mine = ++this.seq;
    this.loading.set(true);
    this.api.searchCandidates({ body: {
      q: null, cursor: null, viewId: null, include: null, limit: QUEUE_LIMIT,
      sort: { field: 'nextDueAt', dir: 'asc' }, filter: queueFilter(this.queue(), this.mine()),
    } }).subscribe({
      next: (r) => { if (mine !== this.seq) return; this.rows.set(r.items); this.more.set(!!r.nextCursor); this.loading.set(false); },
      error: () => { if (mine === this.seq) this.loading.set(false); },
    });
  }

  /** Бал AI основного найму (є після прийняття рейтингу short list). */
  protected aiScore(r: CandidateRowDto): number | null {
    const v = r.primaryApplication?.aiScore;
    return v === null || v === undefined || v === '' ? null : Number(v) || null;
  }
  protected tone(s: number) { return scoreTone(s); }

  protected open(r: CandidateRowDto): void { if (r.primaryApplication) this.peekId.set(r.primaryApplication.id); }

  protected step(d: number): void {
    const r = this.withApp()[this.peekIndex() + d];
    if (r) this.peekId.set(r.primaryApplication!.id);
  }

  protected closePeek(): void {
    const id = this.peekId();
    this.peekId.set(null);
    setTimeout(() => document.querySelector<HTMLElement>(`app-recruiter-home [data-app="${id}"]`)?.focus());
  }
}
