import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningAdminRowDto } from 'api';
import { tap } from 'rxjs';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { ADMIN_STYLES, AdminDepartment, AdminDirectory, PagedList, PickOption, kyivToday, quiet, saveFile } from '../admin/admin-common';
import { AdminPick, AdminProblem } from '../admin/admin-parts';
import { AssignForm } from './assign-form';
import { AssignmentPanel, STATUS_TONE } from './assignment-panel';
import { BulkForm } from './bulk-form';

const FILTERS = ['course', 'department', 'status', 'kind', 'source'];

/** «Призначення»: хто який курс має пройти. Одиничне й масове призначення, запис уже пройденого, вивантаження за тими самими фільтрами. */
@Component({
  selector: 'app-assignments',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiDataTable, UiCell, UiEmptyState, UiStatusBadge, AdminPick, AdminProblem, AssignForm, BulkForm, AssignmentPanel],
  template: `
    <div class="row bar">
      <button uiButton variant="primary" type="button" (click)="form.set('assign')" data-test="open-assign">{{ 'devAdmin.assign.open' | transloco }}</button>
      <button uiButton type="button" (click)="form.set('bulk')" data-test="open-bulk">{{ 'devAdmin.bulk.open' | transloco }}</button>
      @if (canRecord) { <button uiButton type="button" (click)="form.set('record')" data-test="open-record">{{ 'devAdmin.record.open' | transloco }}</button> }
      <button uiButton variant="ghost" type="button" class="push" [disabled]="exporting()" (click)="export()" data-test="export">{{ 'devAdmin.export' | transloco }}</button>
    </div>
    <div class="ui-filters">
      <app-admin-pick class="course" [label]="'devAdmin.course.one' | transloco" [search]="dir.courses" [value]="course()" (picked)="setCourse($event)" data-test="filter-course" />
      <select [attr.aria-label]="'devAdmin.department' | transloco" (change)="set({ department: $any($event.target).value })" data-test="filter-department">
        <option value="">{{ 'devAdmin.anyDepartment' | transloco }}</option>
        @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="d.id === ls.v('department')">{{ pad(d.depth) }}{{ d.name }}</option> }
      </select>
      @for (f of selects; track f.key) {
        <select [attr.aria-label]="f.label | transloco" (change)="setOne(f.key, $any($event.target).value)" [attr.data-test]="'filter-' + f.key">
          <option value="">{{ f.any | transloco }}</option>
          @for (x of f.values; track x) { <option [value]="x" [selected]="x === ls.v(f.key)">{{ f.text + x | transloco }}</option> }
        </select>
      }
      @if (filtered()) { <button uiButton variant="ghost" size="sm" type="button" (click)="reset()" data-test="reset">{{ 'app.resetFilters' | transloco }}</button> }
    </div>
    @if (withoutAccount() > 0) { <p class="note gap" data-test="without-account">{{ 'devAdmin.withoutAccount' | transloco: { n: withoutAccount() } }}</p> }
    @if (list.problem(); as p) { <app-admin-problem [kind]="p" [list]="list" /> }
    @else if (list.loaded() && list.rows().length === 0) {
      <ui-empty-state icon="clipboard-check" [title]="(filtered() ? 'app.nothingFound' : 'devAdmin.assign.empty') | transloco"
                      [description]="(filtered() ? 'app.nothingFoundText' : 'devAdmin.assign.emptyText') | transloco" data-test="assignments-empty" />
    } @else {
      <ui-data-table [columns]="columns" [rows]="list.rows()" [caption]="'devAdmin.tab.assignments' | transloco" [loading]="list.loading()" [hasMore]="!!list.cursor()" [clickable]="true"
                     rowKey="id" [activeKey]="selected()?.id ?? null" (loadMore)="list.load(true)" (rowActivate)="selected.set($event)">
        <ng-template uiCell="kind" let-row>{{ 'devAdmin.kind.' + row.kind | transloco }}</ng-template>
        <ng-template uiCell="status" let-row><ui-status-badge [tone]="tone[row.displayStatus] ?? 'neutral'">{{ 'development.mine.ast.' + row.displayStatus | transloco }}</ui-status-badge></ng-template>
        <ng-template uiCell="dueOn" let-row>{{ row.dueOn | kyivDate }}</ng-template>
        <ng-template uiCell="enrol" let-row>{{ row.lmsEnrolStatus === 'not_needed' ? '' : ('devAdmin.enrol.' + row.lmsEnrolStatus | transloco) }}</ng-template>
      </ui-data-table>
    }
    @if (selected(); as r) { <app-assignment-panel [row]="r" (closed)="selected.set(null)" (changed)="refresh()" /> }
    @switch (form()) {
      @case ('bulk') { <app-bulk-form (closed)="form.set(null)" (saved)="refresh()" /> }
      @case ('assign') { <app-assign-form mode="assign" (closed)="form.set(null)" (saved)="refresh()" /> }
      @case ('record') { <app-assign-form mode="record" (closed)="form.set(null)" (saved)="refresh()" /> }
    }
  `,
  styles: [ADMIN_STYLES, `.bar { margin-bottom: 14px; } .gap { margin-bottom: 12px; } .ui-filters { align-items: flex-end; } .course { width: 300px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Assignments implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly dir = inject(AdminDirectory);
  protected readonly ls = listState('dev-assignments');
  protected readonly canRecord = this.auth.hasPermission(PERMISSIONS.learningCompletionRecord);
  protected readonly tone = STATUS_TONE;
  protected readonly selects = [
    { key: 'status', label: 'devAdmin.status', any: 'devAdmin.anyStatus', text: 'development.mine.ast.', values: ['assigned', 'in_progress', 'overdue', 'completed', 'cancelled'] },
    { key: 'kind', label: 'devAdmin.kind.label', any: 'devAdmin.kind.any', text: 'devAdmin.kind.', values: ['mandatory', 'recommended'] },
    { key: 'source', label: 'devAdmin.source.label', any: 'devAdmin.source.any', text: 'devAdmin.source.', values: ['manual', 'bulk', 'team', 'hr_request', 'rule', 'program', 'idp'] },
  ];
  protected readonly columns: UiColumn[] = ['personName', 'departmentName', 'courseTitle', 'kind', 'status', 'dueOn', 'enrol'].map((key) => ({ key, header: this.i18n.translate(`devAdmin.assign.col.${key}`) }));
  protected readonly departments = signal<AdminDepartment[]>([]);
  protected readonly selected = signal<LearningAdminRowDto | null>(null);
  protected readonly form = signal<'assign' | 'bulk' | 'record' | null>(null);
  protected readonly withoutAccount = signal(0);
  protected readonly exporting = signal(false);
  protected readonly filtered = computed(() => FILTERS.some((k) => !!this.ls.v(k)));
  private readonly chosen = signal<PickOption | null>(null);
  /** Назва курсу з адреси: з вибору або з рядків списку (окремо курс за id сервер не віддає). */
  protected readonly course = computed<PickOption | null>(() => {
    const id = this.ls.v('course');
    if (!id) return null;
    const c = this.chosen();
    return c?.id === id ? c : { id, label: this.list.rows().find((r) => r.courseId === id)?.courseTitle ?? this.i18n.translate('devAdmin.course.fromLink') };
  });

  protected readonly list = new PagedList<LearningAdminRowDto>((cursor) => this.api.listLearningAssignments({ ...this.query(), cursor }, quiet()).pipe(
    tap((p) => this.withoutAccount.set(Number(p.withoutAccount)))), this.ls);

  ngOnInit(): void {
    this.list.load();
    this.dir.departments().subscribe((d) => this.departments.set(d));
  }

  protected pad(depth: number): string { return '\u00a0'.repeat(depth * 3); }
  protected set(patch: Record<string, string>): void { void this.ls.set(patch); this.list.load(); }
  protected setOne(key: string, value: string): void { this.set({ [key]: value }); }
  protected setCourse(c: PickOption | null): void { this.chosen.set(c); this.set({ course: c?.id ?? '' }); }
  protected reset(): void { this.set(Object.fromEntries(FILTERS.map((k) => [k, '']))); }
  protected refresh(): void { this.form.set(null); this.selected.set(null); this.list.load(); }

  protected export(): void {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.api.exportLearningAssignments$Response(this.query(), quiet()).subscribe({
      next: (r) => { this.exporting.set(false); saveFile(r, `assignments-${kyivToday()}.xlsx`); },
      error: () => { this.exporting.set(false); this.toast.error(this.i18n.translate('devAdmin.exportFailed')); },
    });
  }

  private query() {
    const v = (k: string) => this.ls.v(k) || undefined;
    return { courseId: v('course'), departmentId: v('department'), status: v('status'), kind: v('kind'), source: v('source') };
  }
}
