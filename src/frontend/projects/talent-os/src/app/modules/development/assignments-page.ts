import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningAdminRowDto, LearningCourseDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { saveBlob } from '../portal/questionnaire-common';
import { ActionMode, AssignmentActionDialog } from './assignment-action-dialog';
import { AssignDialog } from './assign-dialog';
import { BulkWizard } from './bulk-wizard';
import { DepartmentSelect } from './department-select';
import { ASSIGNMENT_SOURCES, ASSIGNMENT_STATUSES, DEV_STYLES, STATUS_TONE, num, quiet } from './development-common';
import { DevelopmentFeatures } from './development-features';

type Dialog = { kind: 'assign' } | { kind: 'bulk' } | { kind: 'action'; mode: ActionMode; row: LearningAdminRowDto | null };

/**
 * «Призначення курсів» (`/development/assignments`, дозвіл `development.assignment.manage`): список із фільтрами (курс, підрозділ, статус, вид, джерело, прострочені),
 * вивантаження `.xlsx` за тим самим фільтром, призначення одному, масове призначення з переглядом, скасування, ручне проходження, зміна дедлайну.
 * Колонка «немає облікового запису» показує тих, кому не підуть повідомлення (Q-33).
 */
@Component({
  selector: 'app-assignments-page',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiEmptyState, UiStatusBadge, UiIcon, DepartmentSelect, AssignDialog, BulkWizard, AssignmentActionDialog],
  template: `
    <ui-page-header [title]="'development.assignments.title' | transloco" [subtitle]="'development.assignments.subtitle' | transloco">
      <button uiButton type="button" [disabled]="exporting()" (click)="exportXlsx()" data-test="export"><ui-icon name="download" /> {{ 'development.assignments.export' | transloco }}</button>
      <button uiButton type="button" (click)="dialog.set({ kind: 'action', mode: 'record', row: null })" data-test="record-open">{{ 'development.assignments.record' | transloco }}</button>
      <button uiButton type="button" (click)="dialog.set({ kind: 'assign' })" data-test="assign-open">{{ 'development.assignments.assign' | transloco }}</button>
      <button uiButton variant="primary" type="button" (click)="dialog.set({ kind: 'bulk' })" data-test="bulk-open">{{ 'development.assignments.bulk' | transloco }}</button>
    </ui-page-header>

    @if (off()) {
      <ui-empty-state icon="info" [title]="'development.off.title' | transloco" [description]="'development.off.text' | transloco" data-test="assignments-off" />
    } @else {
      <div class="filters">
        <ui-form-field #c [label]="'development.filters.course' | transloco">
          <select [id]="c.controlId" (change)="set('courseId', $any($event.target).value)" data-test="filter-course">
            <option value="">{{ 'development.filters.any' | transloco }}</option>
            @for (k of courses(); track k.id) { <option [value]="k.id">{{ k.title }}</option> }
          </select>
        </ui-form-field>
        <app-department-select [label]="'development.filters.department' | transloco" testId="filter-department" [value]="filters().departmentId" (valueChange)="set('departmentId', $event)" />
        <ui-form-field #st [label]="'development.filters.status' | transloco">
          <select [id]="st.controlId" (change)="set('status', $any($event.target).value)" data-test="filter-status">
            <option value="">{{ 'development.filters.any' | transloco }}</option>
            @for (s of statuses; track s) { <option [value]="s">{{ 'development.status.' + s | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #k [label]="'development.filters.kind' | transloco">
          <select [id]="k.controlId" (change)="set('kind', $any($event.target).value)" data-test="filter-kind">
            <option value="">{{ 'development.filters.any' | transloco }}</option>
            <option value="mandatory">{{ 'development.kind.mandatory' | transloco }}</option>
            <option value="recommended">{{ 'development.kind.recommended' | transloco }}</option>
          </select>
        </ui-form-field>
        <ui-form-field #so [label]="'development.filters.assignmentSource' | transloco">
          <select [id]="so.controlId" (change)="set('source', $any($event.target).value)" data-test="filter-source">
            <option value="">{{ 'development.filters.any' | transloco }}</option>
            @for (s of sources; track s) { <option [value]="s">{{ 'development.assignmentSource.' + s | transloco }}</option> }
          </select>
        </ui-form-field>
        <label class="check"><input type="checkbox" [checked]="filters().overdue === '1'" (change)="set('overdue', $any($event.target).checked ? '1' : '')" data-test="filter-overdue" />
          {{ 'development.filters.overdue' | transloco }}</label>
      </div>
      @if (withoutAccount() > 0) {
        <p class="notice" role="status" data-test="without-account">{{ 'development.assignments.withoutAccount' | transloco: { n: withoutAccount() } }}</p>
      }
      <ui-data-table
        [caption]="'development.assignments.title' | transloco" [columns]="columns()" [rows]="rows()" [hasMore]="nextCursor() !== null" [loading]="loading()" [clickable]="false"
        [emptyTitle]="'development.assignments.empty' | transloco" [emptyDescription]="'development.assignments.emptyText' | transloco"
        [loadMoreLabel]="'development.more' | transloco" [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)">
        <ng-template uiCell="personName" let-row>
          <a [routerLink]="['/development/people', $any(row).personId]" data-test="person-link"><strong>{{ $any(row).personName }}</strong></a>
          <div class="mute small">{{ $any(row).departmentName ?? '—' }}</div>
          @if (!$any(row).hasAccount) { <span class="chip" data-test="no-account">{{ 'development.assignments.noAccount' | transloco }}</span> }
        </ng-template>
        <ng-template uiCell="courseTitle" let-row><span data-test="course-name">{{ $any(row).courseTitle }}</span></ng-template>
        <ng-template uiCell="kind" let-row>{{ 'development.kind.' + $any(row).kind | transloco }}</ng-template>
        <ng-template uiCell="dueOn" let-row><span class="ui-mono" data-test="due">{{ $any(row).dueOn ? ($any(row).dueOn | kyivDate) : '—' }}</span></ng-template>
        <ng-template uiCell="status" let-row>
          <ui-status-badge [tone]="tone($any(row).displayStatus)" data-test="status">{{ 'development.status.' + $any(row).displayStatus | transloco }}</ui-status-badge>
          @if ($any(row).lmsEnrolStatus !== 'not_needed') { <div class="mute small" data-test="enrol">{{ 'development.enrol.' + $any(row).lmsEnrolStatus | transloco }}</div> }
        </ng-template>
        <ng-template uiCell="actions" let-row>
          @if ($any(row).status === 'assigned' || $any(row).status === 'in_progress') {
            <div class="row">
              <button uiButton size="sm" variant="ghost" type="button" (click)="dialog.set({ kind: 'action', mode: 'complete', row: $any(row) })" data-test="row-complete">{{ 'development.assignments.complete' | transloco }}</button>
              <button uiButton size="sm" variant="ghost" type="button" (click)="dialog.set({ kind: 'action', mode: 'due', row: $any(row) })" data-test="row-due">{{ 'development.assignments.due' | transloco }}</button>
              <button uiButton size="sm" variant="ghost" type="button" (click)="dialog.set({ kind: 'action', mode: 'cancel', row: $any(row) })" data-test="row-cancel">{{ 'development.assignments.cancel' | transloco }}</button>
            </div>
          }
        </ng-template>
      </ui-data-table>
    }

    @if (dialog(); as d) {
      @switch (d.kind) {
        @case ('assign') { <app-assign-dialog (done)="changed()" (closed)="dialog.set(null)" /> }
        @case ('bulk') { <app-bulk-wizard (done)="changed()" (closed)="dialog.set(null)" /> }
        @case ('action') { <app-assignment-action-dialog [mode]="d.mode" [row]="d.row" (done)="changed()" (closed)="dialog.set(null)" /> }
      }
    }
  `,
  styles: `${DEV_STYLES} .check { display: flex; gap: 6px; align-items: center; font-size: 13px; padding-bottom: 8px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssignmentsPage implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly i18n = inject(TranslocoService);
  private readonly toast = inject(UiToastService);
  private readonly features = inject(DevelopmentFeatures);

  protected readonly statuses = ASSIGNMENT_STATUSES;
  protected readonly sources = ASSIGNMENT_SOURCES;
  protected readonly tone = (s: string) => STATUS_TONE[s] ?? 'neutral';
  protected readonly rows = signal<LearningAdminRowDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly withoutAccount = signal(0);
  protected readonly loading = signal(false);
  protected readonly exporting = signal(false);
  protected readonly off = signal(false);
  protected readonly courses = signal<LearningCourseDto[]>([]);
  protected readonly dialog = signal<Dialog | null>(null);
  protected readonly filters = signal({ courseId: '', departmentId: '', status: '', kind: '', source: '', overdue: '' });

  protected readonly columns = computed<UiColumn[]>(() => [
    { key: 'personName', header: this.i18n.translate('development.columns.person') },
    { key: 'courseTitle', header: this.i18n.translate('development.columns.course') },
    { key: 'kind', header: this.i18n.translate('development.columns.kind'), width: '130px' },
    { key: 'dueOn', header: this.i18n.translate('development.columns.due'), width: '110px' },
    { key: 'status', header: this.i18n.translate('development.columns.status'), width: '170px' },
    { key: 'actions', header: '', width: '280px' },
  ]);

  ngOnInit(): void {
    this.api.listLearningCourses({ limit: 200 }, quiet()).subscribe({ next: (p) => this.courses.set(p.items), error: () => undefined });
    this.load(true);
  }

  private query() {
    const f = this.filters();
    return {
      ...(f.courseId ? { courseId: f.courseId } : {}), ...(f.departmentId ? { departmentId: f.departmentId } : {}), ...(f.status ? { status: f.status } : {}),
      ...(f.kind ? { kind: f.kind } : {}), ...(f.source ? { source: f.source } : {}), ...(f.overdue ? { overdue: true } : {}),
    };
  }

  protected set(key: string, value: string): void {
    if (this.filters()[key as keyof ReturnType<typeof this.filters>] === value) return;
    this.filters.update((f) => ({ ...f, [key]: value }));
    this.load(true);
  }

  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    this.loading.set(true);
    this.api.listLearningAssignments({ ...this.query(), ...(!reset && this.nextCursor() ? { cursor: this.nextCursor()! } : {}) }, quiet()).subscribe({
      next: (p) => {
        this.rows.update((r) => (reset ? p.items : [...r, ...p.items]));
        this.nextCursor.set(p.nextCursor);
        this.withoutAccount.set(num(p.withoutAccount));
        this.off.set(false);
        this.loading.set(false);
      },
      error: (e) => {
        this.loading.set(false);
        if (e instanceof HttpErrorResponse && e.status === 404) { this.off.set(true); this.features.markOff(); }
      },
    });
  }

  protected changed(): void { this.dialog.set(null); this.load(true); }

  protected exportXlsx(): void {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.api.exportLearningAssignments(this.query()).subscribe({
      next: (body) => { this.exporting.set(false); saveBlob(body, 'learning-assignments.xlsx'); this.toast.success(this.i18n.translate('development.assignments.exported')); },
      error: () => this.exporting.set(false),
    });
  }
}
