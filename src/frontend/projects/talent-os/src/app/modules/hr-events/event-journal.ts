import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, OnInit, afterNextRender, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, HrEventCardDto, HrEventItemDto, HrEventsService, HrEventsSummaryDto, OrgService } from 'api';
import { catchError, filter, map, of } from 'rxjs';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { RealtimeService } from '../../core/realtime/realtime.service';
import { EventBatch } from './event-batch';
import { EventCreate } from './event-create';
import { EventPanel } from './event-panel';
import { EVENT_STYLES, KINDS, STATUS_FILTERS, STATUS_TONE, STEP_CODES, errorText, num, quiet } from './hr-events-common';
import { HrEventsFeatures } from './hr-events-features';

const PAGE_SIZE = 25;
type Tile = 'unfinished' | 'overdue' | 'missing' | 'onec' | 'mismatch';

/**
 * Журнал кадрових подій (`/hr-events`): плитки БВ-6, фільтри, таблиця; бічна панель події (`/hr-events/:id`), ручна подія й пакетне
 * закриття (`/hr-events/new`, `/hr-events/batch`) відкриваються поверх журналу. Усі п'ять плиток — взаємовиключні фільтри-кнопки: «Незавершені», «Прострочені кроки»,
 * «Прострочено підготовку документів» (`missingDocuments`), «Чекає 1С» і «Розбіжності» (`mismatch`); повторний клік знімає фільтр.
 */
@Component({
  selector: 'app-event-journal',
  imports: [
    TranslocoPipe, RouterLink, KyivDatePipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiStatusBadge, UiEmptyState, RouterOutlet,
  ],
  template: `
    <ui-page-header [title]="'hrEvents.title' | transloco" [subtitle]="'hrEvents.subtitle' | transloco">
      @if (canHandle() && !off()) {
        <a uiButton routerLink="/hr-events/batch" data-test="batch-open">{{ 'hrEvents.batch.open' | transloco }}</a>
        <a uiButton variant="primary" routerLink="/hr-events/new" data-test="new-event">{{ 'hrEvents.create.open' | transloco }}</a>
      }
    </ui-page-header>

    @if (off()) {
      <ui-empty-state icon="info" [title]="'hrEvents.off.title' | transloco" [description]="'hrEvents.off.text' | transloco" data-test="events-off" />
    } @else {
      @if (!canHandle()) { <div class="notice" data-test="journal-readonly">{{ 'hrEvents.readonly' | transloco }}</div> }
      <div class="tiles" data-test="tiles">
        <button type="button" class="tile" [attr.aria-pressed]="tileOn() === 'unfinished'" (click)="pickTile('unfinished')" data-test="tile-unfinished">
          <span class="n">{{ summary() ? num(summary()!.unfinished) : '—' }}</span><span class="l">{{ 'hrEvents.tiles.unfinished' | transloco }}</span><span class="k">{{ 'hrEvents.tiles.filter' | transloco }}</span></button>
        <button type="button" class="tile" [attr.aria-pressed]="tileOn() === 'overdue'" (click)="pickTile('overdue')" data-test="tile-overdue">
          <span class="n">{{ summary() ? num(summary()!.overdueSteps) : '—' }}</span><span class="l">{{ 'hrEvents.tiles.overdue' | transloco }}</span><span class="k">{{ 'hrEvents.tiles.filter' | transloco }}</span></button>
        <button type="button" class="tile" [attr.aria-pressed]="tileOn() === 'missing'" (click)="pickTile('missing')" data-test="tile-missing">
          <span class="n">{{ summary() ? num(summary()!.missingDocuments) : '—' }}</span><span class="l">{{ 'hrEvents.tiles.missing' | transloco }}</span><span class="k">{{ 'hrEvents.tiles.filter' | transloco }}</span></button>
        <button type="button" class="tile" [attr.aria-pressed]="tileOn() === 'onec'" (click)="pickTile('onec')" data-test="tile-onec">
          <span class="n">{{ summary() ? num(summary()!.awaitingOneC) : '—' }}</span><span class="l">{{ 'hrEvents.tiles.onec' | transloco }}</span><span class="k">{{ 'hrEvents.tiles.filter' | transloco }}</span></button>
        <button type="button" class="tile" [attr.aria-pressed]="tileOn() === 'mismatch'" (click)="pickTile('mismatch')" data-test="tile-mismatch">
          <span class="n">{{ summary() ? num(summary()!.mismatches) : '—' }}</span><span class="l">{{ 'hrEvents.tiles.mismatch' | transloco }}</span><span class="k">{{ 'hrEvents.tiles.filter' | transloco }}</span></button>
      </div>

      <div class="filters">
        <ui-form-field #k [label]="'hrEvents.filters.kind' | transloco">
          <select [id]="k.controlId" (change)="setFilter('kind', $any($event.target).value)" data-test="filter-kind">
            <option value="">{{ 'hrEvents.filters.any' | transloco }}</option>
            @for (x of kinds; track x) { <option [value]="x" [selected]="filters().kind === x">{{ 'hrEvents.kind.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #s [label]="'hrEvents.filters.status' | transloco">
          <select [id]="s.controlId" (change)="setFilter('status', $any($event.target).value)" data-test="filter-status">
            @for (x of statuses; track x) { <option [value]="x" [selected]="filters().status === x">{{ 'hrEvents.statusFilter.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #st [label]="'hrEvents.filters.step' | transloco">
          <select [id]="st.controlId" (change)="setFilter('step', $any($event.target).value)" data-test="filter-step">
            <option value="">{{ 'hrEvents.filters.any' | transloco }}</option>
            @for (x of steps; track x) { <option [value]="x" [selected]="filters().step === x">{{ 'hrEvents.step.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (departments().length) {
          <ui-form-field #dp [label]="'hrEvents.filters.department' | transloco">
            <select [id]="dp.controlId" (change)="setFilter('departmentId', $any($event.target).value)" data-test="filter-department">
              <option value="">{{ 'hrEvents.filters.any' | transloco }}</option>
              @for (x of departments(); track x.id) { <option [value]="x.id" [selected]="filters().departmentId === x.id">{{ x.name }}</option> }
            </select>
          </ui-form-field>
        }
        <label class="chk"><input type="checkbox" [checked]="filters().mine" (change)="setFilter('mine', $any($event.target).checked ? '1' : '')" data-test="filter-mine" /> {{ 'hrEvents.filters.mine' | transloco }}</label>
        @if (filtered()) { <button uiButton variant="ghost" type="button" (click)="resetFilters()" data-test="filters-reset">{{ 'hrEvents.filters.reset' | transloco }}</button> }
      </div>

      @if (state() === 'error') {
        <div class="notice bad" data-test="journal-error"><b>{{ 'hrEvents.errorTitle' | transloco }}</b>{{ loadError() }}
          <button uiButton size="sm" type="button" (click)="reload()" data-test="journal-retry">{{ 'hrEvents.again' | transloco }}</button></div>
      } @else {
        <ui-data-table
          [caption]="'hrEvents.title' | transloco" [columns]="columns()" [rows]="rows()" [hasMore]="nextCursor() !== null" [loading]="loading()" [clickable]="true"
          rowKey="id" [activeKey]="activeId()" [emptyTitle]="'hrEvents.empty' | transloco" [emptyDescription]="'hrEvents.emptyText' | transloco"
          [loadMoreLabel]="'hrEvents.more' | transloco" [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)" (rowActivate)="open($any($event))">
          <ng-template uiCell="number" let-row><span class="ui-mono" data-test="row-number">{{ $any(row).number }}</span></ng-template>
          <ng-template uiCell="kindName" let-row>{{ $any(row).kindName }}</ng-template>
          <ng-template uiCell="effectiveDate" let-row><span class="ui-mono">{{ $any(row).effectiveDate | kyivDate }}</span></ng-template>
          <ng-template uiCell="currentStepName" let-row>
            @if ($any(row).currentStepName) { {{ $any(row).currentStepName }} } @else {
              <ui-status-badge [tone]="statusTone($any(row).status)">{{ 'hrEvents.status.' + $any(row).status | transloco }}</ui-status-badge> }
            @if ($any(row).mismatchCode) { <span class="chip warn" data-test="row-mismatch">{{ 'hrEvents.tiles.mismatch' | transloco }}</span> }
          </ng-template>
          <ng-template uiCell="currentStepDueOn" let-row>
            @if ($any(row).currentStepDueOn) { <span class="ui-mono">{{ $any(row).currentStepDueOn | kyivDate }}</span> } @else { <span class="mute">—</span> }
            @if ($any(row).overdue) { <ui-status-badge tone="bad" data-test="row-overdue">{{ 'hrEvents.overdue' | transloco }}</ui-status-badge> }
          </ng-template>
          <ng-template uiCell="handlerName" let-row>
            @if ($any(row).mine) { {{ 'hrEvents.you' | transloco }} } @else if ($any(row).handlerName) { {{ $any(row).handlerName }} } @else { <span class="mute">{{ 'hrEvents.panel.noHandler' | transloco }}</span> }
          </ng-template>
        </ui-data-table>
      }

    }
    <router-outlet (activate)="onActivate($event)" />
  `,
  styles: [EVENT_STYLES, `
    .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 12px; margin-bottom: 16px; }
    .tile { position: relative; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 14px; display: flex; flex-direction: column; gap: 2px; text-align: left; font: inherit; color: inherit; min-width: 0; }
    button.tile { cursor: pointer; } button.tile:hover { background: var(--ui-bg-2); }
    button.tile[aria-pressed='true'] { border-color: var(--ui-acc); background: var(--ui-acc-2); }
    .tile .n { font-size: 24px; font-weight: 600; font-variant-numeric: tabular-nums; }
    .tile .l { font-size: 12px; color: var(--ui-ink-2); } .tile .k { font-size: 11px; color: var(--ui-mute); }
    .filters { display: flex; gap: 12px; align-items: flex-end; flex-wrap: wrap; margin-bottom: 12px; }
    .filters ui-form-field { min-width: 150px; }
    .chk { display: inline-flex; gap: 6px; align-items: center; font-size: 13px; padding-bottom: 6px; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventJournal implements OnInit {
  private readonly api = inject(HrEventsService);
  private readonly org = inject(OrgService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly features = inject(HrEventsFeatures);
  private readonly realtime = inject(RealtimeService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  protected readonly num = num;
  protected readonly kinds = KINDS;
  protected readonly steps = STEP_CODES;
  protected readonly statuses = STATUS_FILTERS;
  protected readonly summary = signal<HrEventsSummaryDto | null>(null);
  protected readonly rows = signal<HrEventItemDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly state = signal<'ok' | 'error'>('ok');
  protected readonly loadError = signal('');
  protected readonly off = signal(false);
  protected readonly departments = signal<DepartmentDto[]>([]);
  /** Фільтри й довжина журналу — в адресі (`?status=…&kind=…&pg=2`): панель події й повернення з неї їх не втрачають. */
  private readonly ls = listState('hr-events', { status: 'live' });
  protected readonly filters = signal<{ kind: string; status: string; step: string; departmentId: string; mine: boolean; overdue: boolean; missing: boolean; mismatch: boolean }>(
    { kind: this.ls.v('kind'), status: this.ls.v('status'), step: this.ls.v('step'), departmentId: this.ls.v('departmentId'), mine: this.ls.flag('mine'),
      overdue: this.ls.flag('overdue'), missing: this.ls.flag('missing'), mismatch: this.ls.flag('mismatch') });
  /** Подія, відкрита в панелі (з адреси `/hr-events/:id…`): підсвічується рядок. */
  protected readonly activeId = signal<string | null>(null);
  private seq = 0;

  /** Права тут — лише для видимості кнопок; дії й вкладка «Обміни» перевіряються сервером. */
  protected readonly canHandle = computed(() => this.auth.hasPermission(PERMISSIONS.hrEventHandle));
  protected readonly tileOn = computed<Tile | null>(() => {
    const f = this.filters();
    if (f.overdue) return 'overdue';
    if (f.missing) return 'missing';
    if (f.mismatch) return 'mismatch';
    if (f.step === 'onec') return 'onec';
    return f.status === 'live' && !f.kind && !f.departmentId && !f.mine ? 'unfinished' : null;
  });
  protected readonly filtered = computed(() => {
    const f = this.filters();
    return !!(f.kind || f.step || f.departmentId || f.mine || f.overdue || f.missing || f.mismatch || f.status !== 'live');
  });
  protected readonly statusTone = (s: string) => STATUS_TONE[s] ?? 'neutral';

  /** Заголовки — після завантаження мови (а не в ініціалізаторі поля), тож у тестах і на старті не лишаються ключами. */
  protected readonly columns = toSignal(this.i18n.selectTranslateObject('hrEvents.columns').pipe(map((t: Record<string, string>): UiColumn[] => [
    { key: 'number', header: t['number'] }, { key: 'kindName', header: t['kind'] }, { key: 'departmentName', header: t['department'] },
    { key: 'effectiveDate', header: t['date'], mono: true }, { key: 'currentStepName', header: t['step'] }, { key: 'currentStepDueOn', header: t['due'], mono: true },
    { key: 'handlerName', header: t['handler'] },
  ])), { initialValue: [] as UiColumn[] });

  ngOnInit(): void {
    this.syncActive();
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd), takeUntilDestroyed(this.destroyRef)).subscribe(() => this.syncActive());
    this.reload();
    this.org.listDepartments({}, quiet()).pipe(catchError(() => of([] as DepartmentDto[])), takeUntilDestroyed(this.destroyRef)).subscribe((d) => this.departments.set(d));
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.reload());
  }

  private syncActive(): void {
    const seg = this.router.url.split(/[?#]/)[0].split('/').filter(Boolean);
    this.activeId.set(seg[0] === 'hr-events' && seg[1] && seg[1] !== 'new' && seg[1] !== 'batch' ? seg[1] : null);
  }

  /** Панель, що відкрилась у `router-outlet`: підписуємось на її результат (оновлення журналу, закриття, створення). */
  protected onActivate(cmp: unknown): void {
    if (cmp instanceof EventPanel) {
      cmp.changed.subscribe(() => this.onChanged());
      cmp.closed.subscribe(() => this.close(this.activeId()));
    } else if (cmp instanceof EventCreate) {
      cmp.created.subscribe((c) => this.onCreated(c));
      cmp.closed.subscribe(() => this.close(null, 'new-event'));
    } else if (cmp instanceof EventBatch) {
      cmp.changed.subscribe(() => this.onChanged());
      cmp.closed.subscribe(() => this.close(null, 'batch-open'));
    }
  }

  protected reload(): void { this.loadSummary(); this.load(true); }

  private loadSummary(): void {
    this.api.getHrEventsSummary({}, quiet()).subscribe({
      next: (s) => this.summary.set(s),
      error: (e) => this.onError(e),
    });
  }

  private onError(e: unknown): void {
    if (e instanceof HttpErrorResponse && e.status === 404) { this.off.set(true); this.features.markOff(); }
  }

  /** Keyset-пагінація; `reset` — з першої сторінки. Відповідь застарілого запиту відкидається. */
  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    const seq = ++this.seq;
    this.loading.set(true);
    const f = this.filters();
    const cursor = reset ? undefined : (this.nextCursor() ?? undefined);
    this.api.listHrEvents({
      kind: f.kind || undefined, status: f.status || undefined, step: f.step || undefined, departmentId: f.departmentId || undefined,
      overdue: f.overdue || undefined, missingDocuments: f.missing || undefined, mismatch: f.mismatch || undefined, mine: f.mine || undefined, cursor, limit: PAGE_SIZE,
    }, quiet()).subscribe({
      next: (p) => {
        if (seq !== this.seq) return;
        this.rows.update((r) => (reset ? p.items : [...r, ...p.items]));
        this.nextCursor.set(p.nextCursor ?? null);
        this.state.set('ok');
        this.loading.set(false);
        if (this.ls.pageLoaded(reset, !!p.nextCursor)) this.load(false);
      },
      error: (e) => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        this.onError(e);
        this.loadError.set(errorText(e, this.i18n));
        this.state.set('error');
      },
    });
  }

  protected setFilter(key: 'kind' | 'status' | 'step' | 'departmentId' | 'mine', value: string): void {
    this.filters.update((f) => ({ ...f, [key]: key === 'mine' ? value === '1' : value, overdue: key === 'step' || (key === 'status' && value !== 'live') ? false : f.overdue, missing: key === 'step' || (key === 'status' && value !== 'live') ? false : f.missing, mismatch: key === 'step' || (key === 'status' && value !== 'live') ? false : f.mismatch }));
    this.persist();
    this.load(true);
  }

  protected pickTile(t: Tile): void {
    const base = { kind: '', status: 'live', step: '', departmentId: '', mine: false, overdue: false, missing: false, mismatch: false };
    const on = this.tileOn() === t && t !== 'unfinished';
    this.filters.set(on || t === 'unfinished' ? base : t === 'overdue' ? { ...base, overdue: true } : t === 'missing' ? { ...base, missing: true } : t === 'mismatch' ? { ...base, mismatch: true } : { ...base, step: 'onec' });
    this.persist();
    this.load(true);
  }

  protected resetFilters(): void {
    this.filters.set({ kind: '', status: 'live', step: '', departmentId: '', mine: false, overdue: false, missing: false, mismatch: false });
    this.persist();
    this.load(true);
  }

  /** Фільтри → адреса (значення за замовчуванням з адреси прибираються). */
  private persist(): Promise<void> {
    const f = this.filters();
    return this.ls.set({ kind: f.kind, status: f.status, step: f.step, departmentId: f.departmentId, mine: f.mine, overdue: f.overdue, missing: f.missing, mismatch: f.mismatch });
  }

  /** Панель події відкривається з тим самим станом журналу в адресі (`preserve`). */
  protected open(row: HrEventItemDto): void {
    this.ls.opened(row.id, true);
    void this.router.navigate(['/hr-events', row.id], { queryParamsHandling: 'preserve' });
  }

  /** Дію виконано в панелі/пакетом: плитки й таблиця перечитуються (наступний крок і строк — вже з сервера). */
  protected onChanged(): void { this.reload(); }

  /** Нова подія: фільтри скидаються (вона має бути видна), панель переходить до неї. */
  protected onCreated(card: HrEventCardDto): void {
    this.filters.set({ kind: '', status: 'live', step: '', departmentId: '', mine: false, overdue: false, missing: false, mismatch: false });
    this.reload();
    // скинуті фільтри спершу потрапляють в адресу, потім панель нової події відкривається з нею (`preserve`)
    void this.persist().then(() => this.router.navigate(['/hr-events', card.event.id], { queryParamsHandling: 'preserve' }));
  }

  /** Закриття панелі: фокус на рядок події чи кнопку, що відкрила панель; запасна ціль — заголовок. */
  protected close(eventId: string | null, trigger?: string): void {
    void this.router.navigate(['/hr-events'], { queryParamsHandling: 'preserve' }).then(() => {
      afterNextRender(() => {
        const root = this.host.nativeElement;
        let el: HTMLElement | null = null;
        if (eventId) el = root.querySelector(`[data-row="${eventId}"]`);
        if (!el && trigger) el = root.querySelector(`[data-test="${trigger}"]`);
        if (!el) {
          el = root.querySelector('[data-row]') as HTMLElement | null ?? root.querySelector('h1');
          if (el && el.tagName === 'H1') el.setAttribute('tabindex', '-1');
        }
        el?.focus();
      }, { injector: this.injector });
    });
  }
}
