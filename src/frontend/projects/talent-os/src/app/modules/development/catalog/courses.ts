import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningCourseDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDialog, UiDrawer, UiEmptyState, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { ADMIN_STYLES, PagedList, quiet } from '../admin/admin-common';
import { AdminProblem } from '../admin/admin-parts';
import { CourseForm, DIRECTIONS } from './course-form';

/**
 * «Каталог курсів»: перелік із фільтрами, картка в панелі, створення, зміна, архів і відновлення. Ознаку обов'язковості й періодичність того
 * самого курсу ведуть на сторінці «Види навчання»; звідси на неї лише посилання.
 */
@Component({
  selector: 'app-courses',
  imports: [TranslocoPipe, RouterLink, UiButton, UiDataTable, UiCell, UiEmptyState, UiStatusBadge, UiDrawer, UiDialog, AdminProblem, CourseForm],
  template: `
    <div class="ui-filters">
      <input type="search" [placeholder]="'devAdmin.course.search' | transloco" [attr.aria-label]="'devAdmin.course.search' | transloco" [value]="ls.v('q')"
             (change)="set({ q: $any($event.target).value.trim() })" data-test="courses-q" />
      <select [attr.aria-label]="'devAdmin.course.direction' | transloco" (change)="set({ direction: $any($event.target).value })" data-test="courses-direction">
        <option value="">{{ 'devAdmin.course.anyDirection' | transloco }}</option>
        @for (d of directions; track d) { <option [value]="d" [selected]="d === ls.v('direction')">{{ 'development.types.direction.' + d | transloco }}</option> }
      </select>
      <select [attr.aria-label]="'devAdmin.course.source' | transloco" (change)="set({ source: $any($event.target).value })" data-test="courses-source">
        <option value="">{{ 'devAdmin.course.anySource' | transloco }}</option>
        @for (s of ['hrm', 'lms']; track s) { <option [value]="s" [selected]="s === ls.v('source')">{{ 'devAdmin.course.sources.' + s | transloco }}</option> }
      </select>
      <div class="ui-seg" role="group" [attr.aria-label]="'devAdmin.status' | transloco">
        <button type="button" [attr.aria-pressed]="!archived()" (click)="set({ status: '' })">{{ 'devAdmin.course.active' | transloco }}</button>
        <button type="button" [attr.aria-pressed]="archived()" (click)="set({ status: 'archived' })" data-test="courses-archived">{{ 'devAdmin.course.archived' | transloco }}</button>
      </div>
      @if (canManage) {
        <a class="push" routerLink="/development/training-types" data-test="courses-types">{{ 'devAdmin.course.typesLink' | transloco }}</a>
        <button uiButton variant="primary" type="button" (click)="editing.set('new')" data-test="course-create">{{ 'devAdmin.course.create' | transloco }}</button>
      }
    </div>
    @if (list.problem(); as p) { <app-admin-problem [kind]="p" [list]="list" /> }
    @else if (list.loaded() && list.rows().length === 0) {
      <ui-empty-state icon="book-open" [title]="(filtered() ? 'app.nothingFound' : 'devAdmin.course.empty') | transloco"
                      [description]="(filtered() ? 'app.nothingFoundText' : 'devAdmin.course.emptyText') | transloco" data-test="courses-empty">
        @if (filtered()) { <button uiButton type="button" (click)="set({ q: '', direction: '', source: '', status: '' })">{{ 'app.resetFilters' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      <ui-data-table [columns]="columns" [rows]="list.rows()" [caption]="'devAdmin.tab.courses' | transloco" [loading]="list.loading()" [hasMore]="!!list.cursor()" [clickable]="true"
                     rowKey="id" [activeKey]="selected()?.id ?? null" (loadMore)="list.load(true)" (rowActivate)="selected.set($event)">
        <ng-template uiCell="title" let-row>{{ row.title }}@if (row.fromLms) { <ui-status-badge>{{ 'devAdmin.course.sources.lms' | transloco }}</ui-status-badge> }</ng-template>
        <ng-template uiCell="direction" let-row>{{ 'development.types.direction.' + row.direction | transloco }}</ng-template>
        <ng-template uiCell="format" let-row>{{ 'devAdmin.course.formats.' + row.format | transloco }}</ng-template>
        <ng-template uiCell="hours" let-row>{{ row.hours === null ? '' : ('development.types.hours' | transloco: { n: row.hours }) }}</ng-template>
        <ng-template uiCell="due" let-row>{{ row.defaultDueDays === null ? '' : ('devAdmin.days' | transloco: { n: row.defaultDueDays }) }}</ng-template>
      </ui-data-table>
    }

    @if (selected(); as c) {
      <ui-drawer [title]="c.title" [subtitle]="c.provider" [width]="560" (closed)="selected.set(null)">
        <dl data-test="course-card">
          <dt>{{ 'devAdmin.course.source' | transloco }}</dt><dd>{{ 'devAdmin.course.sources.' + (c.fromLms ? 'lms' : 'hrm') | transloco }}</dd>
          <dt>{{ 'devAdmin.course.direction' | transloco }}</dt><dd>{{ 'development.types.direction.' + c.direction | transloco }}</dd>
          <dt>{{ 'devAdmin.course.format' | transloco }}</dt><dd>{{ 'devAdmin.course.formats.' + c.format | transloco }}</dd>
          @if (c.hours !== null) { <dt>{{ 'devAdmin.course.hours' | transloco }}</dt><dd>{{ c.hours }}</dd> }
          <dt>{{ 'devAdmin.course.dueDays' | transloco }}</dt><dd>{{ c.defaultDueDays === null ? ('devAdmin.course.dueDefault' | transloco) : ('devAdmin.days' | transloco: { n: c.defaultDueDays }) }}</dd>
          @if (c.url) { <dt>{{ 'devAdmin.course.url' | transloco }}</dt><dd><a [href]="c.url" target="_blank" rel="noopener">{{ 'devAdmin.course.open' | transloco }}</a></dd> }
          @if (c.description) { <dt>{{ 'devAdmin.course.description' | transloco }}</dt><dd class="pre">{{ c.description }}</dd> }
        </dl>
        @if (c.fromLms) { <p class="note">{{ 'devAdmin.course.lmsNote' | transloco }}</p> }
        <div uiDrawerActions class="row">
          @if (canManage) {
            @if (c.status === 'active') { <button uiButton variant="primary" type="button" (click)="editing.set(c)" data-test="course-edit">{{ 'devAdmin.edit' | transloco }}</button> }
            @if (!c.fromLms) {
              @if (c.status === 'active') { <button uiButton type="button" (click)="archiving.set(c)" data-test="course-archive">{{ 'devAdmin.archive' | transloco }}</button> }
              @else { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="move(c, false)" data-test="course-restore">{{ 'devAdmin.restore' | transloco }}</button> }
            }
          }
          @if (canAssign && c.status === 'active') { <a uiButton variant="ghost" routerLink="/development/assignments" [queryParams]="{ course: c.id }">{{ 'devAdmin.course.assignments' | transloco }}</a> }
        </div>
      </ui-drawer>
    }
    @if (editing(); as e) { <app-course-form [course]="e === 'new' ? null : e" (closed)="editing.set(null)" (saved)="refresh()" (stale)="refresh()" /> }
    @if (archiving(); as c) {
      <ui-dialog [title]="'devAdmin.course.archiveTitle' | transloco" (closed)="archiving.set(null)">
        <p>{{ 'devAdmin.course.archiveText' | transloco: { title: c.title } }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="archiving.set(null)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy()" (click)="move(c, true)" data-test="course-archive-yes">{{ 'devAdmin.archive' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: [ADMIN_STYLES, `.pre { white-space: pre-line; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Courses {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly ls = listState('dev-courses');
  protected readonly canManage = this.auth.hasPermission(PERMISSIONS.learningCatalogManage);
  protected readonly canAssign = this.auth.hasPermission(PERMISSIONS.learningAssignmentManage);
  protected readonly directions = DIRECTIONS;
  protected readonly archived = computed(() => this.ls.v('status') === 'archived');
  protected readonly filtered = computed(() => ['q', 'direction', 'source', 'status'].some((k) => !!this.ls.v(k)));
  protected readonly columns: UiColumn[] = ['title', 'provider', 'direction', 'format', 'hours', 'due'].map((key) => ({ key, header: this.i18n.translate(`devAdmin.course.col.${key}`) }));
  protected readonly selected = signal<LearningCourseDto | null>(null);
  protected readonly editing = signal<LearningCourseDto | 'new' | null>(null);
  protected readonly archiving = signal<LearningCourseDto | null>(null);
  protected readonly busy = signal(false);

  protected readonly list = new PagedList<LearningCourseDto>((cursor) => this.api.listLearningCourses({
    q: this.ls.v('q') || undefined, direction: this.ls.v('direction') || undefined, source: this.ls.v('source') || undefined, status: this.ls.v('status') || undefined, cursor,
  }, quiet()), this.ls);

  constructor() { this.list.load(); }

  protected set(patch: Record<string, string>): void { void this.ls.set(patch); this.list.load(); }

  protected refresh(): void { this.editing.set(null); this.selected.set(null); this.archiving.set(null); this.list.load(); }

  protected move(c: LearningCourseDto, archive: boolean): void {
    if (this.busy()) return;
    this.busy.set(true);
    (archive ? this.api.archiveLearningCourse({ id: c.id }) : this.api.restoreLearningCourse({ id: c.id })).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate(archive ? 'devAdmin.archived' : 'devAdmin.restored')); this.refresh(); },
      error: () => { this.busy.set(false); this.refresh(); },
    });
  }
}
