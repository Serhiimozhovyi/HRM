import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningTeamEffectivenessDto, LearningTeamRowDto, LearningTeamSummaryDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiPageHeader } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { DEV_STYLES, DevLookups, LoadProblem, PickOption, loadProblem, problemOf, quiet } from './dev-common';
import { PersonPanel } from './person-panel';
import { RecommendDrawer } from './recommend-drawer';
import { DevelopmentNav } from '../development-nav';

const STATUSES = ['overdue', 'in_progress', 'assigned', 'completed'] as const;
const TILES = ['employees', 'inLearningPercent', 'assigned', 'inProgress', 'completed', 'overdue', 'mandatoryCompletionPercent'] as const;

/** «Навчання команди» (`/development/team`): показники області, список людей, рекомендація курсу кільком одразу. */
@Component({
  selector: 'app-team-page',
  imports: [DevelopmentNav, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiEmptyState, PersonPanel, RecommendDrawer],
  template: `
    <ui-page-header [title]="'devTeam.team.title' | transloco" [subtitle]="'devTeam.team.subtitle' | transloco" />
    <app-development-nav />
    @if (problem(); as p) {
      <ui-empty-state icon="graduation" [title]="'devTeam.load.' + p | transloco" [attr.data-test]="'team-' + p">
        @if (p !== 'off') { <button uiButton type="button" (click)="reload()">{{ 'devTeam.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      @if (summary(); as s) {
        <div class="tiles" data-test="team-summary">
          @for (t of tiles; track t) {
            <div class="tile"><small>{{ 'devTeam.team.tile.' + t | transloco }}</small><b [class.bad]="t === 'overdue' && +s[t] > 0">{{ s[t] }}{{ t.endsWith('Percent') ? ' %' : '' }}</b></div>
          }
        </div>
      }
      @if (effect(); as e) {
        <section class="effect" data-test="team-effect">
          <h2>{{ 'devTeam.effect.title' | transloco }}</h2>
          <div class="tiles">
            <div class="tile"><small>{{ 'devTeam.effect.hours' | transloco }}</small><b>{{ e.hours }}</b></div>
            <div class="tile"><small>{{ 'devTeam.effect.perPerson' | transloco }}</small><b>{{ e.hoursPerPerson ?? '—' }}</b></div>
            <div class="tile"><small>{{ 'devTeam.effect.completions' | transloco }}</small><b>{{ e.completions }}</b></div>
            <div class="tile"><small>{{ 'devTeam.effect.rating' | transloco }}</small><b>{{ e.averageRating ?? '—' }}</b>@if (e.averageRating === null) { <small>{{ 'devTeam.effect.fewRatings' | transloco }}</small> }</div>
          </div>
          @if (e.topCourses.length) {
            <p class="hint" data-test="team-top">{{ 'devTeam.effect.top' | transloco }} @for (c of e.topCourses; track c.courseId; let last = $last) { {{ c.courseTitle }} ({{ c.completions }}){{ last ? '' : ', ' }} }</p>
          }
        </section>
      }
      <div class="ui-filters">
        <input type="search" [value]="q()" [placeholder]="'devTeam.team.search' | transloco" [attr.aria-label]="'devTeam.team.search' | transloco" (change)="setQ($any($event.target).value)" (search)="setQ($any($event.target).value)" data-test="team-q" />
        <select [attr.aria-label]="'devTeam.team.status' | transloco" (change)="set({ status: $any($event.target).value })" data-test="team-status">
          <option value="">{{ 'devTeam.team.anyStatus' | transloco }}</option>
          @for (x of statuses; track x) { <option [value]="x" [selected]="x === ls.v('status')">{{ 'devTeam.team.st.' + x | transloco }}</option> }
        </select>
        @if (lookups.departments().length > 1) {
          <select [attr.aria-label]="'devTeam.department' | transloco" (change)="set({ department: $any($event.target).value })" data-test="team-department">
            <option value="">{{ 'devTeam.anyDepartment' | transloco }}</option>
            @for (d of lookups.departments(); track d.id) { <option [value]="d.id" [selected]="d.id === ls.v('department')">{{ d.name }}</option> }
          </select>
        }
        @if (filtered()) { <button uiButton size="sm" variant="ghost" type="button" (click)="resetFilters()">{{ 'app.resetFilters' | transloco }}</button> }
        @if (chosen().length > 0) {
          <button uiButton variant="primary" type="button" (click)="recommending.set(true)" data-test="team-recommend">{{ 'devTeam.team.recommend' | transloco: { n: chosen().length } }}</button>
          <button uiButton size="sm" variant="ghost" type="button" (click)="chosen.set([])">{{ 'devTeam.team.clear' | transloco }}</button>
        }
      </div>
      @if (rows().length === 0 && cursor() && !loading()) {
        <ui-empty-state icon="search" [title]="'devTeam.team.keepLooking' | transloco"><button uiButton type="button" (click)="load(true)" data-test="team-more">{{ 'devTeam.team.more' | transloco }}</button></ui-empty-state>
      } @else {
        <ui-data-table [columns]="columns()" [rows]="rows()" [caption]="'devTeam.team.title' | transloco" [loading]="loading()" [hasMore]="!!cursor()" [clickable]="true" rowKey="personId"
          [activeKey]="open()" [emptyTitle]="(filtered() ? 'app.nothingFound' : 'devTeam.team.empty') | transloco" [emptyDescription]="(filtered() ? 'app.nothingFoundText' : 'devTeam.team.emptyText') | transloco"
          (loadMore)="load(true)" (rowActivate)="show($event)">
          <ng-template uiCell="pick" let-r>
            <input type="checkbox" [checked]="isChosen(r.personId)" [attr.aria-label]="('devTeam.team.pick' | transloco) + ': ' + r.fullName"
              (click)="$event.stopPropagation()" (keydown.enter)="$event.stopPropagation()" (change)="toggle(r)" data-test="team-pick" />
          </ng-template>
          <ng-template uiCell="overdue" let-r><span [class.bad]="+r.overdue > 0">{{ r.overdue }}</span></ng-template>
        </ui-data-table>
      }
    }
    @if (open(); as id) { <app-person-panel [personId]="id" (closed)="open.set(null)" (changed)="reload()" /> }
    @if (recommending()) { <app-recommend-drawer [people]="chosen()" (closed)="recommending.set(false)" (saved)="recommending.set(false); chosen.set([]); reload()" /> }
  `,
  styles: [DEV_STYLES, `h2 { font-size: 14px; font-weight: 600; margin: 0 0 8px; } .effect { margin-bottom: 16px; } .effect .tiles { margin-bottom: 8px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TeamPage implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  protected readonly lookups = inject(DevLookups);
  protected readonly ls = listState('development-team');
  protected readonly perms = PERMISSIONS;
  protected readonly statuses = STATUSES;
  protected readonly tiles = TILES;

  protected readonly q = signal(this.ls.text('q'));
  protected readonly summary = signal<LearningTeamSummaryDto | null>(null);
  /** Ефективність навчання за 365 днів (БВ-6). Не відкрилася — сторінка працює без неї. */
  protected readonly effect = signal<LearningTeamEffectivenessDto | null>(null);
  protected readonly rows = signal<LearningTeamRowDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly chosen = signal<PickOption[]>([]);
  protected readonly open = signal<string | null>(null);
  protected readonly recommending = signal(false);
  protected readonly filtered = computed(() => !!(this.q() || this.ls.v('status') || this.ls.v('department')));
  protected readonly columns = computed<UiColumn[]>(() => {
    const h = (key: string, width?: string): UiColumn => ({ key, header: this.i18n.translate(`devTeam.team.col.${key}`), width });
    return [...(this.has(PERMISSIONS.learningAssignTeam) ? [h('pick', '44px')] : []), h('fullName'), h('positionName'), h('assigned', '110px'), h('inProgress', '110px'), h('completedYear', '130px'), h('overdue', '120px')];
  });
  private request = 0;

  ngOnInit(): void { this.lookups.loadDepartments(); this.reload(); }

  protected has(p: string): boolean { return this.auth.hasPermission(p); }
  protected isChosen(id: string): boolean { return this.chosen().some((p) => p.id === id); }
  protected toggle(r: LearningTeamRowDto): void {
    this.chosen.update((l) => (l.some((p) => p.id === r.personId) ? l.filter((p) => p.id !== r.personId) : [...l, { id: r.personId, label: r.fullName }]));
  }
  protected show(r: LearningTeamRowDto): void { this.ls.opened(r.personId, true); this.open.set(r.personId); }

  /** Прізвище — лише в пам'яті вкладки, не в адресі. */
  protected setQ(value: string): void {
    const q = value.trim();
    if (q === this.q()) return;
    this.q.set(q);
    this.ls.setText('q', q);
    void this.ls.set({});
    this.load(false);
  }
  protected set(patch: Record<string, string>): void { void this.ls.set(patch); this.reload(); }
  protected resetFilters(): void { this.q.set(''); this.ls.setText('q', ''); this.set({ status: '', department: '' }); }

  protected reload(): void {
    this.problem.set(null);
    const department = this.ls.v('department');
    this.api.getLearningTeamSummary({ departmentId: department || undefined }, quiet()).subscribe({
      next: (s) => { if (department === this.ls.v('department')) this.summary.set(s); }, error: () => this.summary.set(null),
    });
    this.api.getLearningTeamEffectiveness({ departmentId: department || undefined }, quiet()).subscribe({
      next: (e) => { if (department === this.ls.v('department')) this.effect.set(e); }, error: () => this.effect.set(null),
    });
    this.load(false);
  }

  protected load(more: boolean): void {
    const request = ++this.request;
    this.loading.set(true);
    this.api.listLearningTeam({
      departmentId: this.ls.v('department') || undefined, status: this.ls.v('status') || undefined, q: this.q() || undefined, cursor: more ? this.cursor() ?? undefined : undefined,
    }, quiet()).subscribe({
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
        // Підрозділ з адреси більше не доступний: показуємо всю область, а не глухий кут.
        if (problemOf(e).code === 'department_not_found' && this.ls.v('department')) this.set({ department: '' });
        else this.problem.set(loadProblem(e));
      },
    });
  }
}
