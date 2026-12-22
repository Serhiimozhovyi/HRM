import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, ElementRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { ActivatedRoute, ParamMap, Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable } from 'rxjs';
import { UiButton, UiDrawer, UiEmptyState, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { InboxRoutes, InboxTarget } from './inbox-routes';
import { CompleteDialog } from '../onboarding/dialogs/complete-dialog';
import { DecisionAction } from './decision-action';
import { MeetingAction } from './meeting-action';
import { LearningAssignAction, LearningReviewAction, LearningRunAction } from '../development/learning-actions';
import { LearningTriggerRunDto, VeteranSuggestionDto } from 'api';
import { HrAlertAction } from '../reports/hr-alert-action';
import { HrRequestAction } from './hr-request-action';
import { VeteranAcceptAction, VeteranApproveAction, VeteranHandOverAction, VeteranNextAction } from '../veterans/veteran-actions';

/** Ліміт рядків повного списку однієї черги (`?queue=`). */
export const FULL_LIMIT = 50;

/** Рядок черги на головній: нейтральний заголовок, предмет, строк і посилання на екран дії. */
export interface HomeRow {
  key: string;
  title: string;
  subject?: string | null;
  meta?: string | null;
  dueOn?: string | null;
  overdue?: boolean;
  link?: string | null;
  kind?: string | null;
  module?: string | null;
  /** Дані джерела для дії в панелі. */
  extra?: Record<string, unknown>;
}

/** Відповідь джерела. `total`/`overdueTotal` — серверні підсумки всього джерела (лише для його області). */
export interface HomePage {
  rows: HomeRow[];
  total?: number | null;
  overdueTotal?: number | null;
  truncated?: boolean;
  /** Ключ підпису межі вибірки без серверного порядку (F-301), напр. «Показано останні отримані анкети». */
  note?: string | null;
}

/**
 * Плитка-фільтр. `param` — серверний фільтр (новий запит), `local` — фільтр уже отриманої вибірки
 * (вид дії, прострочення): тоді число на плитці підписане «У показаних: N» (F-302), бо повного підсумку немає.
 * `count` — серверне число для плитки, якщо воно є.
 */
export interface HomeTile {
  key: string;
  param?: unknown;
  local?: (r: HomeRow) => boolean;
  count?: (p: HomePage) => number | null | undefined;
}

export interface HomeQueueConfig {
  /** Ключ текстів `home.queue.<role>.*`. */
  role: string;
  tiles: readonly HomeTile[];
  load: (tile: HomeTile) => Observable<HomePage>;
  /** Перехід «до всіх»: «Вхідні» з фільтром модуля або власний реєстр джерела (за доступом, F-201). */
  all?: { kind: 'inbox' | 'registry'; url: string; queryParams?: Record<string, string> };
  /** Відомий стан тогла: функцію вимкнено — без запиту. */
  off?: () => boolean;
  /** Порожня черга (без даних за типовою плиткою) згортається в один рядок «Немає … — що робити» (`home.queue.<role>.compact`). */
  compactEmpty?: boolean;
  /** Ліміт прев'ю на головній. */
  limit?: number;
  /** Дія, яку можна виконати прямо в панелі: рішення по фіналісту (F-006), «Виконано» задачі, «Зустріч відбулась» (F-104). */
  action?: (r: HomeRow) => HomeAction | null;
  /** Пункт з прямої адреси, якого немає серед показаних рядків (інша плитка, далі ліміту): панель відкривається й читає його сама. */
  unlisted?: (key: string) => HomeRow;
}

export type HomeAction =
  | { kind: 'decision'; applicationId: string }
  | { kind: 'complete'; taskId: string; title: string; category: string; workEmail: string | null }
  | { kind: 'meeting'; checkpointId: string }
  | { kind: 'learningAssign'; requestId: string; dueOn: string | null }
  | { kind: 'learningRun'; run: LearningTriggerRunDto }
  | { kind: 'learningReview'; planId: string; version: number | string }
  | { kind: 'veteranAccept'; suggestion: VeteranSuggestionDto }
  | { kind: 'veteranNextAction'; caseId: string }
  | { kind: 'veteranHandOver'; caseId: string }
  | { kind: 'veteranApprove'; postId: string }
  | { kind: 'hrAlert'; alertId: string }
  | { kind: 'hrRequest'; requestId: string };

type Failure = 'error' | 'forbidden' | 'off';

/**
 * Віджет черги на головній (каркас PR 2): плитки-фільтри, стани, панель 640 px з дією за правом.
 * Спершу фільтр, потім ліміт; запізнілі відповіді попереднього фільтра ігноруються.
 */
@Component({
  selector: 'app-home-queue',
  imports: [RouterLink, TranslocoPipe, UiButton, UiDrawer, UiEmptyState, UiStatusBadge, KyivDatePipe, DecisionAction, MeetingAction, CompleteDialog, LearningAssignAction, LearningRunAction, LearningReviewAction,
    VeteranAcceptAction, VeteranNextAction, VeteranHandOverAction, VeteranApproveAction, HrAlertAction, HrRequestAction],
  template: `
    @let c = config();
    @let t = 'home.queue.' + c.role;
    @if (compact()) {
      <section class="hq compact" [attr.data-test]="'home-queue-' + c.role" [attr.aria-label]="t + '.title' | transloco">
        <h2 tabindex="-1" data-test="hq-title">{{ t + '.title' | transloco }}</h2>
        <span class="ui-mute" data-test="hq-compact">{{ t + '.compact' | transloco }}</span>
      </section>
    } @else {
    <section class="hq card" [attr.data-test]="'home-queue-' + c.role" [attr.aria-label]="t + '.title' | transloco">
      <header class="hd">
        <h2 tabindex="-1" data-test="hq-title">{{ t + '.title' | transloco }}</h2>
        @if (page()?.note; as n) { <span class="ui-mute small" data-test="hq-note">{{ n | transloco }}</span> }
        @if (page()?.truncated && page(); as p) {
          <span class="ui-mute small" data-test="hq-truncated">{{ 'home.queue.common.truncated' | transloco: { shown: p.rows.length, total: p.total ?? p.rows.length } }}</span>
        }
      </header>

      @if (c.tiles.length > 1) {
        <div class="tiles" role="group" [attr.aria-label]="t + '.title' | transloco">
          @for (tile of c.tiles; track tile.key) {
            <button type="button" class="tile" [class.on]="active().key === tile.key" [attr.aria-pressed]="active().key === tile.key"
                    (click)="setTile(tile)" [attr.data-test]="'hq-tile-' + tile.key">
              <span class="l">{{ t + '.filters.' + tile.key | transloco }}</span>
              @if (tileCount(tile); as n) {
                @if (n.shown) {
                  <span class="n ui-mute" data-test="hq-tile-shown">{{ 'home.queue.common.shownCount' | transloco: { n: n.value } }}</span>
                } @else {
                  <span class="n ui-mono" data-test="hq-tile-count">{{ n.value }}</span>
                }
              }
            </button>
          }
        </div>
      }

      @if (failure(); as f) {
        <div class="state" [attr.role]="f === 'error' ? 'alert' : null" [attr.data-test]="'hq-' + f">
          <p>{{ t + '.' + f | transloco }}</p>
          @if (f === 'error') { <button uiButton size="sm" type="button" (click)="reload()" data-test="hq-retry">{{ 'home.queue.common.retry' | transloco }}</button> }
        </div>
      } @else if (loading() && !page()) {
        <div class="skel" aria-hidden="true"><span></span><span></span><span></span></div>
      } @else {
        <ul [class.busy]="loading()">
          @for (r of visible(); track r.key; let i = $index) {
            <li>
              <button type="button" class="row" [class.active]="peekKey() === r.key" [attr.data-key]="r.key" (click)="open(r)"
                      aria-haspopup="dialog" data-test="hq-row">
                <span class="who"><strong>{{ r.title }}</strong>
                  @if (r.subject) { <span class="ui-mute">{{ r.subject }}</span> }</span>
                <span class="meta ui-mute">{{ r.meta ?? '' }}</span>
                <span class="due ui-mono">
                  @if (r.dueOn) { {{ r.dueOn | kyivDate }} }
                  @if (r.overdue) { <ui-status-badge tone="bad">{{ 'home.queue.common.overdue' | transloco }}</ui-status-badge> }
                </span>
                <span class="closed ui-mute">
                  @if (target(r).state !== 'open') {
                    <span data-test="hq-row-closed">{{ (target(r).state === 'off' ? 'home.queue.common.sectionOff' : 'home.queue.common.sectionClosed') | transloco }}</span>
                  }
                </span>
              </button>
            </li>
          } @empty {
            @if (noMatchShown()) {
              <ui-empty-state icon="search" [title]="'home.queue.common.noMatchShown' | transloco" data-test="hq-no-match" />
            } @else if (isDefault()) {
              <ui-empty-state icon="circle-check" [title]="t + '.firstDay' | transloco" data-test="hq-first-day" />
            } @else {
              <ui-empty-state icon="circle-check" [title]="t + '.empty' | transloco" data-test="hq-empty" />
            }
          }
        </ul>
        @if (c.all; as all) {
          <div class="foot">
            @if (allTarget(); as at) {
              @if (at.state === 'open') {
                <a [routerLink]="all.url" [queryParams]="all.queryParams ?? null" data-test="hq-all">
                  {{ (all.kind === 'inbox' ? 'home.queue.common.showAllInbox' : 'home.queue.common.showAllRegistry') | transloco }}</a>
              } @else {
                <span class="ui-mute" data-test="hq-all-closed">{{ 'home.queue.common.registryClosed' | transloco }}</span>
              }
            }
          </div>
        }
      }
    </section>
    }

    @if (peekRow(); as r) {
      <ui-drawer [title]="r.title" [subtitle]="r.subject ?? null" [position]="position()" [canPrev]="peekIndex() > 0 && !actionBusy()"
                 [canNext]="peekIndex() >= 0 && peekIndex() < visible().length - 1 && !actionBusy()"
                 [closeLabel]="'peek.close' | transloco" [prevLabel]="'home.queue.common.prev' | transloco" [nextLabel]="'home.queue.common.next' | transloco"
                 (closed)="closePeek()" (prev)="step(-1)" (next)="step(1)">
        <dl class="facts" data-test="hq-detail">
          @if (r.meta) { <dt>{{ 'home.queue.common.where' | transloco }}</dt><dd>{{ r.meta }}</dd> }
          @if (r.dueOn) { <dt>{{ 'home.queue.common.due' | transloco }}</dt><dd>{{ r.dueOn | kyivDate }}
            @if (r.overdue) { <ui-status-badge tone="bad">{{ 'home.queue.common.overdue' | transloco }}</ui-status-badge> }</dd> }
        </dl>
        @switch (actionOf(r)?.kind) {
          @case ('decision') {
            <app-decision-action [applicationId]="$any(actionOf(r)).applicationId" [fullLink]="target(r).state === 'open' ? r.link! : null" (done)="onDone()" />
          }
          @case ('complete') {
            <button uiButton variant="primary" type="button" (click)="completing.set($any(actionOf(r)))" data-test="hq-complete">{{ 'home.queue.common.complete' | transloco }}</button>
          }
          @case ('meeting') {
            <app-meeting-action [checkpointId]="$any(actionOf(r)).checkpointId" (done)="onDone()" />
          }
          @case ('learningAssign') {
            <app-learning-assign [requestId]="$any(actionOf(r)).requestId" [dueOnDefault]="$any(actionOf(r)).dueOn" (done)="onDone()" />
          }
          @case ('learningRun') { <app-learning-run [run]="$any(actionOf(r)).run" (done)="onDone()" (kept)="onKept()" /> }
          @case ('learningReview') {
            <app-learning-review [planId]="$any(actionOf(r)).planId" [version]="$any(actionOf(r)).version" (done)="onDone()" />
          }
          @case ('veteranAccept') { <app-veteran-accept [suggestion]="$any(actionOf(r)).suggestion" (accepted)="onKept()" (dismissed)="onDone()" /> }
          @case ('veteranNextAction') { <app-veteran-next-action [caseId]="$any(actionOf(r)).caseId" (saved)="onKept()" /> }
          @case ('veteranHandOver') { <app-veteran-hand-over [caseId]="$any(actionOf(r)).caseId" (done)="onDone()" (kept)="onKept()" /> }
          @case ('veteranApprove') { <app-veteran-approve [postId]="$any(actionOf(r)).postId" (done)="onDone()" (kept)="onKept()" /> }
          @case ('hrRequest') { <app-hr-request-action [requestId]="$any(actionOf(r)).requestId" (changed)="onKept()" (busyChange)="actionBusy.set($event)" /> }
          @case ('hrAlert') { <app-hr-alert [alertId]="$any(actionOf(r)).alertId" (done)="onDone()" (kept)="onKept()" /> }
          @default {
            @switch (target(r).state) {
              @case ('open') {
                <a uiButton variant="primary" [routerLink]="r.link!" data-test="hq-open">{{ 'home.queue.common.open' | transloco }}</a>
              }
              @case ('off') { <p class="ui-mute" data-test="hq-section-off">{{ 'home.queue.common.sectionOff' | transloco }}</p> }
              @default { <p class="ui-mute" data-test="hq-section-closed">{{ 'home.queue.common.sectionClosed' | transloco }}</p> }
            }
          }
        }
      </ui-drawer>
    }
    @if (completing(); as t) {
      <app-complete-dialog [taskId]="t.taskId" [title]="t.title" [category]="t.category" [workEmail]="t.workEmail"
                           (done)="completing.set(null); onDone()" (closed)="completing.set(null)" />
    }
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 14px; font-size: 13px; margin-bottom: 12px; }
    .hd { display: flex; align-items: baseline; gap: 12px; margin-bottom: 8px; }
    h2 { font-size: 14px; font-weight: 600; margin: 0; }
    .small { font-size: 12px; }
    .tiles { display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 8px; }
    .tile { display: inline-flex; gap: 8px; align-items: baseline; border: 1px solid var(--ui-line); background: var(--ui-bg); border-radius: 999px;
      padding: 5px 12px; cursor: pointer; font: 500 12px var(--ui-sans); color: var(--ui-ink); min-height: 32px; }
    .tile:hover { border-color: var(--ui-line-2); }
    .tile.on { border-color: var(--ui-acc); background: var(--ui-acc-2); color: var(--ui-acc); }
    .n { font-size: 12px; }
    ul { list-style: none; margin: 0; padding: 0; } ul.busy { opacity: .6; }
    .row { width: 100%; display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 180px) 210px 150px; gap: 10px; align-items: center; text-align: left;
      min-height: 48px; border: 0; border-bottom: 1px solid var(--ui-line); background: none; padding: 6px 4px; cursor: pointer; font: 13px var(--ui-sans); color: var(--ui-ink); }
    .row:hover, .row.active { background: var(--ui-bg-2); }
    .who, .meta { display: flex; flex-direction: column; min-width: 0; } .who > *, .meta { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .meta { font-size: 12px; display: block; }
    .due { font-size: 12px; display: flex; gap: 6px; align-items: center; }
    .closed { font-size: 11px; white-space: nowrap; text-align: right; }
    .foot { margin-top: 8px; font-size: 12px; }
    .compact { display: flex; align-items: baseline; gap: 12px; padding: 8px 14px; margin-bottom: 8px; border: 1px dashed var(--ui-line); border-radius: var(--ui-r-2); font-size: 13px; }
    .compact h2 { font-size: 13px; white-space: nowrap; }
    .state { padding: 16px 4px; display: flex; flex-direction: column; gap: 8px; align-items: flex-start; } .state p { margin: 0; }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 40px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
    .facts { display: grid; grid-template-columns: 120px 1fr; gap: 6px 12px; margin: 0 0 16px; font-size: 13px; }
    dt { color: var(--ui-mute); } dd { margin: 0; display: flex; gap: 8px; align-items: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HomeQueue {
  readonly config = input.required<HomeQueueConfig>();
  /** Плитку зберігати в адресі (`?tile=`): після повернення з картки фільтр лишається (повний список черги). */
  readonly persistTile = input(false);

  private readonly routes = inject(InboxRoutes);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly host = inject(ElementRef<HTMLElement>);

  protected readonly active = signal<HomeTile>({ key: '' });
  protected readonly page = signal<HomePage | null>(null);
  protected readonly loading = signal(true);
  protected readonly failure = signal<Failure | null>(null);
  /** Відкритий пункт (`?peek=<роль>:<ключ>`): адресу можна передати, «Назад» закриває панель. */
  private readonly peekParam = signal<string | null>(null);
  private readonly query = signal<ParamMap | null>(null);
  private seq = 0;
  private loadedKey: string | null = null;

  protected readonly isDefault = computed(() => this.active().key === this.config().tiles[0]?.key);
  protected readonly visible = computed(() => {
    const rows = this.page()?.rows ?? [];
    const f = this.active().local;
    return (f ? rows.filter(f) : rows).slice(0, this.config().limit ?? 50);
  });
  /** Обрізана вибірка не містить збігів за локальним фільтром — це не «нуль» усього джерела. */
  protected readonly noMatchShown = computed(() => !!this.active().local && (this.page()?.rows.length ?? 0) > 0 && this.visible().length === 0);
  protected readonly peekKey = computed(() => {
    const p = this.peekParam();
    const prefix = `${this.config().role}:`;
    return p && p.startsWith(prefix) ? p.slice(prefix.length) : null;
  });
  protected readonly peekIndex = computed(() => this.visible().findIndex((r) => r.key === this.peekKey()));
  /** Пункт, на якому лишається панель після дії, що змінила чергу (F-109/1): рядок міг вийти з відкритих, а результат дії ще на екрані. */
  private readonly held = signal<HomeRow | null>(null);
  protected readonly peekRow = computed(() => {
    const row = this.visible()[this.peekIndex()];
    if (row) return row;
    const h = this.held();
    if (h && h.key === this.peekKey()) return h;
    const key = this.peekKey(), make = this.config().unlisted;
    return key && make && !this.loading() && !this.failure() ? make(key) : null;
  });
  protected readonly position = computed(() => (this.peekIndex() < 0 ? null : `${this.peekIndex() + 1} / ${this.visible().length}`));
  /** Порожня черга за типовою плиткою: нічого не відфільтровано, даних немає — окремі великі блоки не потрібні. */
  protected readonly compact = computed(() => !!this.config().compactEmpty && this.isDefault() && !this.loading() && !this.failure()
    && this.page() !== null && this.page()!.rows.length === 0 && !this.peekKey());
  protected readonly allTarget = computed<InboxTarget | null>(() => {
    const all = this.config().all;
    if (!all) return null;
    // Посилання на ту саму адресу з тими самими параметрами нічого не відкриває — не показуємо.
    const here = this.query();
    const path = this.router.url.split(/[?#]/)[0];
    if (here && path === all.url && Object.entries(all.queryParams ?? {}).every(([k, v]) => here.get(k) === v)) return null;
    return this.routes.resolve(all.url);
  });

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((m) => { this.query.set(m); this.peekParam.set(m.get('peek')); });
    // Конфігурація змінилась (інший користувач чи область) — усе з нуля, без старих рядків і лічильників.
    effect(() => { this.config(); untracked(() => this.reset()); });
  }

  private reset(): void {
    this.held.set(null);
    const saved = this.persistTile() ? this.query()?.get('tile') : null;
    this.active.set(this.config().tiles.find((x) => x.key === saved) ?? this.config().tiles[0] ?? { key: '' });
    this.page.set(null);
    this.loadedKey = null;
    this.load();
  }

  protected target(r: HomeRow): InboxTarget { return this.routes.resolve(r.link); }
  protected actionOf(r: HomeRow): HomeAction | null { return this.config().action?.(r) ?? null; }
  /** Відкритий діалог «Виконано» (чинний діалог задачі адаптації з обов'язковими полями). */
  protected readonly completing = signal<Extract<HomeAction, { kind: 'complete' }> | null>(null);

  protected tileCount(tile: HomeTile): { value: number; shown: boolean } | null {
    const p = this.page();
    if (!p) return null;
    const server = tile.count?.(p);
    if (server !== null && server !== undefined) return { value: server, shown: false };
    if (tile.local) return { value: p.rows.filter(tile.local).length, shown: true };
    return null;
  }

  protected setTile(tile: HomeTile): void {
    if (this.active().key === tile.key) return;
    this.active.set(tile);
    if (this.persistTile()) {
      void this.router.navigate([], { relativeTo: this.route, queryParams: { tile: tile.key === this.config().tiles[0]?.key ? null : tile.key }, queryParamsHandling: 'merge', replaceUrl: true });
    }
    if (this.keyOf(tile) !== this.loadedKey) this.load();
  }

  reload(): void { this.loadedKey = null; this.load(); }

  private keyOf(tile: HomeTile): string { return JSON.stringify(tile.param ?? null); }

  private load(): void {
    const c = this.config();
    const tile = this.active();
    const mine = ++this.seq;
    this.failure.set(null);
    if (c.off?.()) { this.loading.set(false); this.page.set(null); this.failure.set('off'); return; }
    this.loading.set(true);
    c.load(tile).subscribe({
      next: (p) => {
        if (mine !== this.seq) return;
        this.page.set(p);
        this.loadedKey = this.keyOf(tile);
        this.loading.set(false);
      },
      error: (e: unknown) => {
        if (mine !== this.seq) return;
        this.loading.set(false);
        // Втрата доступу чи збій: старі рядки, панель і лічильники не лишаються.
        this.page.set(null);
        const status = e instanceof HttpErrorResponse ? e.status : 0;
        this.failure.set(status === 403 ? 'forbidden' : status === 404 ? 'off' : 'error');
        if (this.peekKey()) this.closePeek(false);
      },
    });
  }

  protected open(r: HomeRow): void {
    if (this.held()?.key !== r.key) this.held.set(null);
    void this.router.navigate([], { relativeTo: this.route, queryParams: { peek: `${this.config().role}:${r.key}` }, queryParamsHandling: 'merge',
      replaceUrl: !!this.peekKey() });
  }

  /** Дія в панелі триває (запит до сервера): перехід до іншого пункту заблоковано. */
  protected readonly actionBusy = signal(false);

  protected step(d: number): void {
    if (this.actionBusy()) return;
    const r = this.visible()[this.peekIndex() + d];
    if (r) this.open(r);
  }

  protected closePeek(focus = true): void {
    const key = this.peekKey();
    this.held.set(null);
    this.actionBusy.set(false);
    void this.router.navigate([], { relativeTo: this.route, queryParams: { peek: null }, queryParamsHandling: 'merge', replaceUrl: true }).then(() => {
      if (focus) setTimeout(() => this.rowEl(key)?.focus());
    });
  }

  /** Дію виконано в панелі: перечитати поточний фільтр і перейти до наступного (або попереднього) пункту. */
  protected onDone(): void {
    const i = this.peekIndex();
    const before = this.visible();
    const neighbour = before[i + 1] ?? before[i - 1] ?? null;
    this.reload();
    if (neighbour) this.open(neighbour); else this.closePeek(false);
    // Фокус — на наступному рядку або на заголовку черги, якщо вона спорожніла (F-304/1).
    setTimeout(() => (neighbour ? this.rowEl(neighbour.key) : (this.host.nativeElement as HTMLElement).querySelector<HTMLElement>('[data-test="hq-title"]'))?.focus());
  }

  /** Дію виконано, але панель лишається на результаті (повернута справа, нова позиція звернення): лише перечитати чергу. */
  protected onKept(): void {
    this.held.set(this.peekRow());
    this.reload();
  }

  private rowEl(key: string | null): HTMLElement | null {
    if (!key) return null;
    return [...(this.host.nativeElement as HTMLElement).querySelectorAll<HTMLElement>('[data-test="hq-row"]')].find((e) => e.dataset['key'] === key) ?? null;
  }
}
