import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, ElementRef, OnInit, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CandidateRowDto, CandidateViewDto, RecruitingService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiPageHeader, UiTabs } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { SearchField } from '../../../core/search-field';
import { CandidatePeek } from './candidate-peek';
import { ReserveDialog } from './reserve-dialog';

const PAGE_SIZE = 20;
/** Коротший запит сервер не приймає (400 `search_too_short`). */
const MIN_SEARCH = 3;

@Component({
  selector: 'app-candidate-list',
  imports: [
    SearchField, RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell,
    HasPermissionDirective, KyivDatePipe, CandidatePeek, ReserveDialog, UiTabs,
  ],
  template: `
    <ui-page-header [title]="'candidates.title' | transloco" [subtitle]="'candidates.subtitle' | transloco">
      <a *hasPermission="perms.candidateWrite" uiButton variant="primary" routerLink="new" data-test="new-candidate">
        {{ 'candidates.create' | transloco }}
      </a>
    </ui-page-header>

    @if (views().length) {
      <ui-tabs class="views" idPrefix="cand" [tabs]="tabs()" [selected]="viewKey()" [label]="'candidates.views' | transloco" (selectedChange)="pickView($event)" />
    }
    <div class="ui-filters">
      <app-search-field [label]="'candidates.search' | transloco" [value]="term()" (searched)="find($event)" />
      <select [attr.aria-label]="'candidates.reserve.filter' | transloco" (change)="setReserve($any($event.target).value)" data-test="filter-reserve">
        @for (o of reserveOptions; track o) { <option [value]="o" [selected]="ls.v('reserve') === o">{{ 'candidates.reserve.filters.' + (o || 'any') | transloco }}</option> }
      </select>
      @if (tooShort()) { <span class="ui-mute" role="status" data-test="search-short">{{ 'candidates.searchShort' | transloco }}</span> }
    </div>
    @if (canWrite && picked().size) {
      <div class="bulk" role="region" [attr.aria-label]="'candidates.bulk.label' | transloco" data-test="bulk-bar">
        <span>{{ 'candidates.bulk.picked' | transloco: { n: picked().size } }}</span>
        <button uiButton size="sm" type="button" (click)="reserve('enter')" data-test="bulk-reserve-enter">{{ 'candidates.reserve.enter' | transloco }}</button>
        <button uiButton size="sm" type="button" (click)="reserve('leave')" data-test="bulk-reserve-leave">{{ 'candidates.reserve.leave' | transloco }}</button>
        <button uiButton size="sm" variant="ghost" type="button" (click)="pickShown()" data-test="bulk-all">{{ 'candidates.bulk.all' | transloco }}</button>
        <button uiButton size="sm" variant="ghost" type="button" (click)="picked.set(noneSet)" data-test="bulk-clear">{{ 'candidates.bulk.clear' | transloco }}</button>
      </div>
    }

    <div [attr.role]="views().length ? 'tabpanel' : null" [id]="'cand-panel-' + viewKey()" [attr.aria-labelledby]="views().length ? 'cand-tab-' + viewKey() : null">
    <ui-data-table
      [caption]="'candidates.title' | transloco"
      [columns]="columns"
      [rows]="rows()"
      [hasMore]="nextCursor() !== null"
      [loading]="loading()"
      [clickable]="true"
      rowKey="id"
      [activeKey]="peekId()"
      [emptyTitle]="(narrowed() ? 'app.nothingFound' : 'candidates.empty') | transloco"
      [emptyDescription]="(narrowed() ? 'app.nothingFoundText' : 'candidates.emptyText') | transloco"
      [loadMoreLabel]="'candidates.loadMore' | transloco"
      [loadingLabel]="'app.loading' | transloco"
      (loadMore)="load()"
      (rowActivate)="open($any($event))"
    >
      <ng-template uiCell="pick" let-row>
        <input type="checkbox" class="pick" [checked]="picked().has($any(row).id)" [attr.aria-label]="'candidates.bulk.pick' | transloco: { name: $any(row).fullName }"
               (click)="$event.stopPropagation()" (keydown.enter)="$event.stopPropagation()" (change)="toggle($any(row).id)" data-test="pick" />
      </ng-template>
      <ng-template uiCell="reserveDays" let-row>
        @if ($any(row).reserveSince) { <span data-test="reserve-days">{{ 'candidates.reserve.days' | transloco: { n: +($any(row).reserveDays ?? 0) } }}</span> }
      </ng-template>
      <ng-template uiCell="phones" let-row>{{ $any(row).phones.join(', ') }}</ng-template>
      <ng-template uiCell="createdAt" let-row>{{ $any(row).createdAt | kyivDate }}</ng-template>
    </ui-data-table>
    </div>

    @if (reserving(); as action) {
      <app-reserve-dialog [action]="action.kind" [ids]="action.ids" [bulk]="true" (done)="onReserved()" (closed)="reserving.set(null)" />
    }

    @if (peekId(); as cid) {
      <app-candidate-peek [candidateId]="cid" [fallbackName]="peekName()" (closed)="closePeek()" (changed)="reload()" />
    }
  `,
  styles: `
    .views { display: block; overflow-x: auto; margin-bottom: 12px; }
    .bulk { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; margin-bottom: 12px; padding: 8px 12px; font-size: 13px; background: var(--ui-bg-2); border: 1px solid var(--ui-line); border-radius: var(--ui-r); }
    .pick { width: 16px; height: 16px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CandidateList implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly route = inject(ActivatedRoute);
  private readonly host = inject(ElementRef<HTMLElement>);
  private readonly query = toSignal(this.route.queryParamMap, { initialValue: this.route.snapshot.queryParamMap });
  /** Відкрита швидка картка кандидата (?peek=id): посилання можна передати, «Назад» закриває панель. */
  protected readonly peekId = computed(() => this.query().get('peek'));
  protected readonly peekName = computed(() => this.rows().find((r) => r.id === this.peekId())?.fullName ?? null);

  protected readonly perms = PERMISSIONS;
  /** Пошук і довжина списку — в адресі (`?q=…&pg=2`): «Назад» із картки відновлює їх. */
  protected readonly ls = listState('candidates');
  protected readonly term = signal(this.ls.text('q'));
  protected readonly rows = signal<CandidateRowDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  private seq = 0;

  /** Вид (системний чи власний) — у `?view=`, резерв — у `?reserve=1|0`. Вид задає весь фільтр, тож вибір одного скидає інше. */
  protected readonly views = signal<CandidateViewDto[]>([]);
  protected readonly tabs = computed(() => this.views().map((v) => ({ key: v.id, label: v.name, count: v.count === null ? null : Number(v.count) })));
  protected readonly viewKey = computed(() => this.ls.v('view') || (this.views().find((v) => v.isDefault) ?? this.views()[0])?.id || 'all');
  protected readonly reserveOptions = ['', '1', '0'];
  protected readonly narrowed = computed(() => !!this.term() || !!this.ls.v('view') || !!this.ls.v('reserve'));
  protected readonly tooShort = computed(() => this.term().length > 0 && this.term().length < MIN_SEARCH);

  protected readonly canWrite = inject(AuthService).hasPermission(PERMISSIONS.candidateWrite);
  protected readonly noneSet: ReadonlySet<string> = new Set();
  protected readonly picked = signal<ReadonlySet<string>>(this.noneSet);
  /** Відкрите вікно масової дії: перелік зафіксовано на момент відкриття. */
  protected readonly reserving = signal<{ kind: 'enter' | 'leave'; ids: string[] } | null>(null);

  protected readonly columns: UiColumn[] = [...(this.canWrite ? ['pick'] : []), 'fullName', 'email', 'phones', 'city', 'source', 'reserveDays', 'createdAt'].map((k) => ({
    key: k, header: this.i18n.translate(`candidates.columns.${k === 'source' ? 'sourceCode' : k}`), mono: k === 'createdAt', width: k === 'pick' ? '56px' : undefined,
  }));

  ngOnInit(): void {
    this.load(true);
    this.loadViews();
  }

  /** Види з лічильниками; без них список працює, лише без вкладок. */
  private loadViews(): void {
    this.api.listCandidateViews({ counts: true }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({ next: (v) => this.views.set(v), error: () => undefined });
  }

  protected pickView(id: string): void {
    const def = this.views().find((v) => v.isDefault)?.id;
    void this.ls.set({ view: id === def ? '' : id, reserve: '' });
    this.reload();
  }

  protected setReserve(value: string): void {
    void this.ls.set({ reserve: value, view: '' });
    this.reload();
  }

  protected toggle(id: string): void {
    this.picked.update((s) => { const n = new Set(s); if (!n.delete(id)) n.add(id); return n; });
  }

  protected pickShown(): void { this.picked.set(new Set(this.rows().map((r) => r.id))); }

  protected reserve(kind: 'enter' | 'leave'): void { this.reserving.set({ kind, ids: [...this.picked()] }); }

  protected onReserved(): void {
    this.reload();
    this.loadViews();
  }

  /** Новий пошук — запит з першої сторінки. */
  protected find(q: string): void {
    // пошук (ПІБ, email, телефон) — лише в пам'яті вкладки, не в адресі
    this.ls.setText('q', q);
    this.term.set(q);
    void this.ls.set({});
    this.reload();
  }

  protected reload(): void {
    this.rows.set([]);
    this.nextCursor.set(null);
    // Дія стосується лише того, що людина бачить: інший вибір рядків — обрати наново.
    this.picked.set(this.noneSet);
    this.load(true);
  }

  /** `reset` — новий пошук з першої сторінки: попередній запит скасовується (його відповідь відкидається). */
  protected load(reset = false): void {
    if (this.loading() && !reset) return;
    if (this.tooShort()) { this.seq++; this.loading.set(false); return; }
    const seq = ++this.seq;
    this.loading.set(true);
    const cursor = reset ? null : this.nextCursor();
    const reserve = this.ls.v('reserve');
    this.api.searchCandidates({ body: {
      q: this.term() || null, cursor, limit: PAGE_SIZE, sort: null, include: null,
      viewId: this.ls.v('view') || null, filter: reserve ? { inReserve: reserve === '1' } : null,
    } }).subscribe({
      next: (p) => {
        if (seq !== this.seq) return;
        this.rows.update((r) => (reset ? p.items : [...r, ...p.items]));
        this.nextCursor.set(p.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(!cursor, !!p.nextCursor)) this.load();
      },
      error: (e: HttpErrorResponse) => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        // Вид з адреси вже видалено — повертаємось до всіх кандидатів.
        if (e.status === 404 && this.ls.v('view')) { void this.ls.set({ view: '' }); this.load(true); }
      },
    });
  }

  /** Рядок відкриває швидку картку без переходу; повна картка кандидата — з панелі. */
  protected open(row: CandidateRowDto): void {
    this.ls.opened(row.id, true);
    void this.router.navigate([], { relativeTo: this.route, queryParams: { peek: row.id }, queryParamsHandling: 'merge', replaceUrl: !!this.peekId() });
  }

  protected closePeek(): void {
    const id = this.peekId();
    void this.router.navigate([], { relativeTo: this.route, queryParams: { peek: null }, queryParamsHandling: 'merge', replaceUrl: true }).then(() => {
      // після того, як пастка фокуса панелі поверне фокус, ставимо його на рядок, з якого відкривали
      setTimeout(() => (this.host.nativeElement as HTMLElement).querySelector<HTMLElement>(`tr[data-row="${id}"]`)?.focus());
    });
  }
}
