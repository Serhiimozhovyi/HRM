import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningTeamRowDto, LearningTeamSummaryDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { DepartmentSelect } from './department-select';
import { DEV_STYLES, num, quiet } from './development-common';
import { DevelopmentFeatures } from './development-features';
import { RecommendDialog } from './recommend-dialog';

const STATUSES = ['assigned', 'in_progress', 'completed', 'overdue'] as const;

/**
 * «Навчання команди» (`/development/team`, дозвіл `development.team.read`): плитки (у навчанні %, завершення обов'язкових %, прострочено), таблиця працівників області
 * з фільтрами підрозділу, статусу й пошуку, перехід до картки навчання працівника та «Рекомендувати курс» (дозвіл `development.assign.team`).
 */
@Component({
  selector: 'app-development-team',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiEmptyState, DepartmentSelect, RecommendDialog],
  template: `
    <ui-page-header [title]="'development.team.title' | transloco" [subtitle]="'development.team.subtitle' | transloco">
      @if (canRecommend()) {
        <button uiButton variant="primary" type="button" [disabled]="selected().length === 0" (click)="dialog.set(true)" data-test="recommend-open">
          {{ 'development.team.recommend' | transloco }}@if (selected().length) { ({{ selected().length }}) }
        </button>
      }
    </ui-page-header>

    @if (off()) {
      <ui-empty-state icon="info" [title]="'development.off.title' | transloco" [description]="'development.off.text' | transloco" data-test="team-off" />
    } @else {
      @if (summary(); as s) {
        <div class="tiles" data-test="tiles">
          <div class="tile" data-test="tile-employees"><span class="l">{{ 'development.team.tiles.employees' | transloco }}</span><span class="n">{{ num(s.employees) }}</span></div>
          <div class="tile" data-test="tile-learning"><span class="l">{{ 'development.team.tiles.inLearning' | transloco }}</span><span class="n">{{ num(s.inLearningPercent) }}%</span>
            <span class="s">{{ 'development.team.tiles.inProgress' | transloco: { n: num(s.inProgress) } }}</span></div>
          <div class="tile" data-test="tile-mandatory"><span class="l">{{ 'development.team.tiles.mandatory' | transloco }}</span><span class="n">{{ num(s.mandatoryCompletionPercent) }}%</span>
            <span class="s">{{ 'development.team.tiles.completed' | transloco: { n: num(s.completed) } }}</span></div>
          <div class="tile" data-test="tile-overdue"><span class="l">{{ 'development.team.tiles.overdue' | transloco }}</span><span class="n" [class.bad]="num(s.overdue) > 0">{{ num(s.overdue) }}</span></div>
        </div>
      }

      <div class="filters">
        <app-department-select [label]="'development.filters.department' | transloco" testId="filter-department" [value]="departmentId()" (valueChange)="setDepartment($event)" />
        <ui-form-field #st [label]="'development.filters.status' | transloco">
          <select [id]="st.controlId" (change)="setStatus($any($event.target).value)" data-test="filter-status">
            <option value="">{{ 'development.filters.any' | transloco }}</option>
            @for (s of statuses; track s) { <option [value]="s">{{ 'development.team.status.' + s | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #q [label]="'development.filters.search' | transloco">
          <input [id]="q.controlId" type="search" [value]="query()" (keydown.enter)="setQuery($any($event.target).value)" (change)="setQuery($any($event.target).value)" data-test="filter-q" />
        </ui-form-field>
      </div>

      <ui-data-table
        [caption]="'development.team.title' | transloco" [columns]="columns()" [rows]="rows()" [hasMore]="next() !== null" [loading]="loading()" [clickable]="false"
        [emptyTitle]="'development.team.empty' | transloco" [emptyDescription]="'development.team.emptyText' | transloco"
        [loadMoreLabel]="'development.more' | transloco" [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)">
        <ng-template uiCell="pick" let-row>
          <input type="checkbox" [checked]="isSelected($any(row).personId)" (click)="toggle($any(row).personId)" [attr.aria-label]="$any(row).fullName" data-test="row-select" />
        </ng-template>
        <ng-template uiCell="fullName" let-row>
          <a [routerLink]="['/development/people', $any(row).personId]" data-test="person-link"><strong>{{ $any(row).fullName }}</strong></a>
          <div class="mute small">{{ $any(row).positionName ?? '—' }}</div>
        </ng-template>
        <ng-template uiCell="assigned" let-row><span data-test="cnt-assigned">{{ num($any(row).assigned) }}</span></ng-template>
        <ng-template uiCell="inProgress" let-row><span data-test="cnt-progress">{{ num($any(row).inProgress) }}</span></ng-template>
        <ng-template uiCell="completedYear" let-row><span data-test="cnt-completed">{{ num($any(row).completedYear) }}</span></ng-template>
        <ng-template uiCell="overdue" let-row>
          @if (num($any(row).overdue) > 0) { <span class="chip bad" data-test="cnt-overdue">{{ num($any(row).overdue) }}</span> } @else { <span class="mute" data-test="cnt-overdue">0</span> }
        </ng-template>
      </ui-data-table>
    }

    @if (dialog()) { <app-recommend-dialog [personIds]="selected()" (done)="recommended()" (closed)="dialog.set(false)" /> }
  `,
  styles: `${DEV_STYLES} .tile .n.bad { color: var(--ui-bad, var(--ui-warn)); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DevelopmentTeam implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly features = inject(DevelopmentFeatures);

  protected readonly num = num;
  protected readonly statuses = STATUSES;
  protected readonly summary = signal<LearningTeamSummaryDto | null>(null);
  protected readonly rows = signal<LearningTeamRowDto[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly off = signal(false);
  protected readonly departmentId = signal('');
  protected readonly status = signal('');
  protected readonly query = signal('');
  protected readonly selected = signal<string[]>([]);
  protected readonly dialog = signal(false);
  protected readonly canRecommend = computed(() => this.auth.hasPermission(PERMISSIONS.learningAssignTeam));

  protected readonly columns = computed<UiColumn[]>(() => [
    ...(this.canRecommend() ? [{ key: 'pick', header: '', width: '40px' }] : []),
    { key: 'fullName', header: this.i18n.translate('development.team.columns.person') },
    { key: 'assigned', header: this.i18n.translate('development.team.columns.assigned'), width: '120px' },
    { key: 'inProgress', header: this.i18n.translate('development.team.columns.inProgress'), width: '120px' },
    { key: 'completedYear', header: this.i18n.translate('development.team.columns.completed'), width: '150px' },
    { key: 'overdue', header: this.i18n.translate('development.team.columns.overdue'), width: '120px' },
  ]);

  ngOnInit(): void { this.refresh(); }

  private refresh(): void {
    this.summary.set(null);
    this.api.getLearningTeamSummary({ ...(this.departmentId() ? { departmentId: this.departmentId() } : {}) }, quiet()).subscribe({
      next: (s) => { this.summary.set(s); this.off.set(false); },
      error: (e) => { if (e instanceof HttpErrorResponse && e.status === 404) { this.off.set(true); this.features.markOff(); } },
    });
    this.load(true);
  }

  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    this.loading.set(true);
    this.api.listLearningTeam({
      ...(this.departmentId() ? { departmentId: this.departmentId() } : {}), ...(this.status() ? { status: this.status() } : {}),
      ...(this.query().trim() ? { q: this.query().trim() } : {}), ...(!reset && this.next() ? { cursor: this.next()! } : {}),
    }, quiet()).subscribe({
      next: (p) => { this.rows.update((r) => (reset ? p.items : [...r, ...p.items])); this.next.set(p.nextCursor); this.loading.set(false); },
      error: () => { this.loading.set(false); if (reset) this.rows.set([]); },
    });
  }

  protected setDepartment(v: string): void { if (v === this.departmentId()) return; this.departmentId.set(v); this.selected.set([]); this.refresh(); }
  protected setStatus(v: string): void { this.status.set(v); this.load(true); }
  protected setQuery(v: string): void { if (v === this.query()) return; this.query.set(v); this.load(true); }
  protected isSelected(id: string): boolean { return this.selected().includes(id); }
  protected toggle(id: string): void {
    this.selected.update((s) => (s.includes(id) ? s.filter((x) => x !== id) : s.length < 50 ? [...s, id] : s));
  }
  protected recommended(): void { this.dialog.set(false); this.selected.set([]); this.refresh(); }
}
