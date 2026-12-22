import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { HttpContext } from '@angular/common/http';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, ReserveKeyPositionDto, ReserveNominationDto, ReserveSummaryDto } from 'api';
import { Observable, map } from 'rxjs';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiPageHeader, UiStatusBadge, UiTabs } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { DEV_STYLES, DevLookups, LoadProblem, loadProblem, problemOf, quiet } from '../team/dev-common';
import { KeyPositionCreate } from './key-position-create';
import { READINESS, READINESS_TONES } from './nominate-drawer';
import { NominationPanel } from './nomination-panel';
import { ReserveProposals } from './reserve-proposals';
import { DevelopmentNav } from '../development-nav';

type Row = ReserveKeyPositionDto | ReserveNominationDto;
const COVERAGE = ['none', 'not_ready', 'ready'] as const;
const TILES = ['keyPositions', 'covered', 'readyNow', 'withoutSuccessors', 'nominees', 'mentors', 'reviewOverdue'] as const;

/** «Кадровий резерв» (`/development/reserve`): ключові посади й наступники. Список наступників читається лише на своїй вкладці: кожне читання — у журналі доступу. */
@Component({
  selector: 'app-reserve-page',
  imports: [DevelopmentNav, TranslocoPipe, RouterLink, KyivDatePipe, UiPageHeader, UiButton, UiTabs, UiDataTable, UiCell, UiStatusBadge, UiEmptyState, KeyPositionCreate, NominationPanel, ReserveProposals],
  template: `
    <ui-page-header [title]="'devTeam.reserve.title' | transloco" [subtitle]="'devTeam.reserve.subtitle' | transloco">
      @if (manages && !problem()) { <button uiButton variant="primary" type="button" (click)="creating.set(true)" data-test="key-create">{{ 'devTeam.key.create' | transloco }}</button> }
    </ui-page-header>
    <app-development-nav />
    @if (problem(); as p) {
      <ui-empty-state icon="alert" [title]="'devTeam.load.' + p | transloco" [attr.data-test]="'reserve-' + p">
        @if (p !== 'off') { <button uiButton type="button" (click)="reload()">{{ 'devTeam.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      @if (summary(); as s) {
        <div class="tiles" data-test="reserve-summary">
          @for (t of tiles; track t) { <div class="tile"><small>{{ 'devTeam.reserve.tile.' + t | transloco }}</small><b [class.bad]="t === 'reviewOverdue' && +s[t] > 0">{{ s[t] }}</b></div> }
        </div>
      }
      <ui-tabs [tabs]="tabs()" [selected]="tab()" idPrefix="reserve" (selectedChange)="set({ tab: $event === 'positions' ? '' : $event })" />
      <div role="tabpanel" class="panel" [id]="'reserve-panel-' + tab()" [attr.aria-labelledby]="'reserve-tab-' + tab()">
        @if (tab() === 'proposals') { <app-reserve-proposals /> } @else {
        <div class="ui-filters">
          @if (tab() === 'positions') {
            <select [attr.aria-label]="'devTeam.key.coverage' | transloco" (change)="set({ coverage: $any($event.target).value })" data-test="coverage">
              <option value="">{{ 'devTeam.reserve.anyCoverage' | transloco }}</option>
              @for (x of coverage; track x) { <option [value]="x" [selected]="x === ls.v('coverage')">{{ 'devTeam.coverage.' + x | transloco }}</option> }
            </select>
          } @else {
            <select [attr.aria-label]="'devTeam.nomination.readiness' | transloco" (change)="set({ readiness: $any($event.target).value })" data-test="readiness-filter">
              <option value="">{{ 'devTeam.reserve.anyReadiness' | transloco }}</option>
              @for (x of readiness; track x) { <option [value]="x" [selected]="x === ls.v('readiness')">{{ 'devTeam.readiness.' + x | transloco }}</option> }
            </select>
            <label class="check"><input type="checkbox" [checked]="ls.flag('due')" (change)="set({ due: !ls.flag('due') })" data-test="due" />{{ 'devTeam.reserve.due' | transloco }}</label>
          }
          @if (lookups.departments().length > 1) {
            <select [attr.aria-label]="'devTeam.department' | transloco" (change)="set({ department: $any($event.target).value })">
              <option value="">{{ 'devTeam.anyDepartment' | transloco }}</option>
              @for (d of lookups.departments(); track d.id) { <option [value]="d.id" [selected]="d.id === ls.v('department')">{{ d.name }}</option> }
            </select>
          }
        </div>
        <ui-data-table [columns]="columns()" [rows]="rows()" [caption]="'devTeam.reserve.title' | transloco" [loading]="loading()" [hasMore]="!!cursor()" [clickable]="true" rowKey="id" [activeKey]="open()"
          [emptyTitle]="'devTeam.reserve.empty.' + tab() | transloco" [emptyDescription]="(tab() === 'positions' && manages ? 'devTeam.reserve.emptyText' : 'devTeam.reserve.emptyRead') | transloco" (loadMore)="load(true)" (rowActivate)="show($event)">
          <ng-template uiCell="coverage" let-r><ui-status-badge [tone]="r.coverage === 'ready' ? 'ok' : r.coverage === 'none' ? 'bad' : 'warn'">{{ 'devTeam.coverage.' + r.coverage | transloco }}</ui-status-badge></ng-template>
          <ng-template uiCell="person" let-r>{{ r.person.fullName }}<br /><span class="ui-mute">{{ r.person.positionName }}</span></ng-template>
          <ng-template uiCell="readiness" let-r><ui-status-badge [tone]="tones[r.readiness] ?? 'neutral'">{{ 'devTeam.readiness.' + r.readiness | transloco }}</ui-status-badge></ng-template>
          <ng-template uiCell="nextReviewOn" let-r>@if (r.nextReviewOn) { <span [class.bad]="r.reviewOverdue">{{ r.nextReviewOn | kyivDate }}</span> } @else { — }</ng-template>
        </ui-data-table>
        }
      </div>
    }
    @if (creating()) { <app-key-position-create (closed)="creating.set(false)" /> }
    @if (open(); as id) { <app-nomination-panel [nominationId]="id" (closed)="open.set(null)" (changed)="reload()" /> }
  `,
  styles: [DEV_STYLES, `.panel { padding-top: 12px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReservePage implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  protected readonly lookups = inject(DevLookups);
  protected readonly ls = listState('development-reserve');
  protected readonly manages = inject(AuthService).hasPermission(PERMISSIONS.learningReserveManage);
  /** Пропозиції бачить той, хто веде резерв і сам призначає навчання. */
  private readonly proposes = this.manages && inject(AuthService).hasPermission(PERMISSIONS.learningAssignmentManage);
  /** Наставників сервер керівнику не показує (завжди 0), тож і плитки в нього немає. */
  protected readonly tiles = TILES.filter((t) => t !== 'mentors' || this.manages);
  protected readonly coverage = COVERAGE;
  protected readonly readiness = READINESS;
  protected readonly tones = READINESS_TONES;

  private readonly tabKeys = ['positions', 'people', ...(this.proposes ? ['proposals'] : [])];

  protected readonly summary = signal<ReserveSummaryDto | null>(null);
  protected readonly rows = signal<Row[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly creating = signal(false);
  protected readonly open = signal<string | null>(null);
  protected readonly tab = computed(() => this.tabKeys.find((k) => k === this.ls.v('tab')) ?? 'positions');
  protected readonly tabs = computed(() => this.tabKeys.map((key) => ({ key, label: this.i18n.translate(`devTeam.reserve.tab.${key}`) })));
  protected readonly columns = computed<UiColumn[]>(() =>
    (this.tab() === 'positions' ? ['positionName', 'departmentName', 'coverage', 'successors', 'nextReviewOn'] : ['person', 'positionName', 'keyPositionDepartmentName', 'readiness', 'nextReviewOn'])
      .map((key) => ({ key, header: this.i18n.translate(`devTeam.reserve.col.${key}`) })));
  private request = 0;

  ngOnInit(): void { this.lookups.loadDepartments(); this.reload(); }

  protected set(patch: Record<string, string | boolean>): void {
    void this.ls.set(patch);
    if ('tab' in patch) this.rows.set([]);
    if ('department' in patch) this.reload(); else this.load(false);
  }

  protected show(r: Row): void {
    if ('person' in r) { this.ls.opened(r.id, true); this.open.set(r.id); return; }
    this.ls.opened(r.id);
    void this.router.navigate(['/development/reserve/key-positions', r.id]);
  }

  protected reload(): void {
    this.problem.set(null);
    const department = this.ls.v('department');
    this.api.getReserveSummary({ departmentId: department || undefined }, quiet()).subscribe({
      next: (s) => { if (department === this.ls.v('department')) this.summary.set(s); }, error: () => this.summary.set(null),
    });
    this.load(false);
  }

  private page(cursor: string | undefined, ctx: HttpContext): Observable<{ items: Row[]; nextCursor: string | null }> {
    const departmentId = this.ls.v('department') || undefined;
    return this.tab() === 'positions'
      ? this.api.listReserveKeyPositions({ departmentId, coverage: this.ls.v('coverage') || undefined, cursor }, ctx).pipe(map((p) => p))
      : this.api.listReserveNominations({ departmentId, readiness: this.ls.v('readiness') || undefined, reviewDue: this.ls.flag('due') || undefined, cursor }, ctx).pipe(map((p) => p));
  }

  protected load(more: boolean): void {
    const request = ++this.request;
    if (this.tab() === 'proposals') return;
    this.loading.set(true);
    this.page(more ? this.cursor() ?? undefined : undefined, quiet()).subscribe({
      next: (p) => {
        if (request !== this.request) return;
        this.rows.set(more ? [...this.rows(), ...p.items] : p.items);
        this.cursor.set(p.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(!more, !!p.nextCursor)) this.load(true);
      },
      error: (e: unknown) => {
        if (request !== this.request) return;
        this.loading.set(false);
        if (problemOf(e).code === 'department_not_found' && this.ls.v('department')) this.set({ department: '' });
        else this.problem.set(loadProblem(e));
      },
    });
  }
}
