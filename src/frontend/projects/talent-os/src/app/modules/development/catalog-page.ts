import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningCourseDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { CourseFormDialog } from './course-form-dialog';
import { DEV_STYLES, DIRECTIONS, hoursLabel, quiet } from './development-common';
import { DevelopmentFeatures } from './development-features';

/**
 * «Каталог курсів» (`/development/catalog`): таблиця з пошуком і фільтрами напряму, джерела й статусу. Курси з LMS позначені «з LMS» і лише для читання (змінюються
 * напрям і строк за замовчуванням). Створення, редагування й архівування курсів HRM — з дозволом `development.catalog.manage`; решта ролей лише обирають курс.
 */
@Component({
  selector: 'app-catalog-page',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiEmptyState, UiStatusBadge, CourseFormDialog],
  template: `
    <ui-page-header [title]="'development.catalog.title' | transloco" [subtitle]="'development.catalog.subtitle' | transloco">
      @if (canManage()) {
        <button uiButton variant="primary" type="button" (click)="edit.set({ course: null })" data-test="course-create">{{ 'development.catalog.create' | transloco }}</button>
      }
    </ui-page-header>
    @if (off()) {
      <ui-empty-state icon="info" [title]="'development.off.title' | transloco" [description]="'development.off.text' | transloco" data-test="catalog-off" />
    } @else {
      <div class="filters">
        <ui-form-field #q [label]="'development.filters.search' | transloco">
          <input [id]="q.controlId" type="search" [value]="query()" (keydown.enter)="setQuery($any($event.target).value)" (change)="setQuery($any($event.target).value)" data-test="filter-q" />
        </ui-form-field>
        <ui-form-field #d [label]="'development.filters.direction' | transloco">
          <select [id]="d.controlId" (change)="set('direction', $any($event.target).value)" data-test="filter-direction">
            <option value="">{{ 'development.filters.any' | transloco }}</option>
            @for (o of directions; track o) { <option [value]="o">{{ 'development.direction.' + o | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #s [label]="'development.filters.source' | transloco">
          <select [id]="s.controlId" (change)="set('source', $any($event.target).value)" data-test="filter-source">
            <option value="">{{ 'development.filters.any' | transloco }}</option>
            <option value="hrm">{{ 'development.source.hrm' | transloco }}</option>
            <option value="lms">{{ 'development.source.lms' | transloco }}</option>
          </select>
        </ui-form-field>
        <ui-form-field #st [label]="'development.filters.status' | transloco">
          <select [id]="st.controlId" (change)="set('status', $any($event.target).value)" data-test="filter-status">
            <option value="active">{{ 'development.courseStatus.active' | transloco }}</option>
            <option value="archived">{{ 'development.courseStatus.archived' | transloco }}</option>
          </select>
        </ui-form-field>
      </div>
      <ui-data-table
        [caption]="'development.catalog.title' | transloco" [columns]="columns()" [rows]="rows()" [hasMore]="next() !== null" [loading]="loading()" [clickable]="false"
        [emptyTitle]="'development.catalog.empty' | transloco" [loadMoreLabel]="'development.more' | transloco" [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)">
        <ng-template uiCell="title" let-row>
          <strong data-test="course-name">{{ $any(row).title }}</strong>
          @if ($any(row).fromLms) { <span class="chip" data-test="from-lms">{{ 'development.source.lms' | transloco }}</span> }
          @if ($any(row).archivedFromSourceAt) { <span class="chip warn" data-test="source-archived">{{ 'development.catalog.removedFromSource' | transloco }}</span> }
          @if ($any(row).provider) { <div class="mute small">{{ $any(row).provider }}</div> }
        </ng-template>
        <ng-template uiCell="direction" let-row>{{ 'development.direction.' + $any(row).direction | transloco }}</ng-template>
        <ng-template uiCell="format" let-row>{{ 'development.format.' + $any(row).format | transloco }}</ng-template>
        <ng-template uiCell="hours" let-row>{{ hours($any(row).hours) }}</ng-template>
        <ng-template uiCell="status" let-row>
          <ui-status-badge [tone]="$any(row).status === 'active' ? 'ok' : 'neutral'">{{ 'development.courseStatus.' + $any(row).status | transloco }}</ui-status-badge>
        </ng-template>
        <ng-template uiCell="actions" let-row>
          @if (canManage()) {
            <div class="row">
              <button uiButton size="sm" variant="ghost" type="button" (click)="edit.set({ course: $any(row) })" data-test="course-edit">{{ 'development.catalog.edit' | transloco }}</button>
              @if (!$any(row).fromLms) {
                <button uiButton size="sm" variant="ghost" type="button" (click)="toggleArchive($any(row))" data-test="course-archive">
                  {{ ($any(row).status === 'active' ? 'development.catalog.archive' : 'development.catalog.restore') | transloco }}
                </button>
              }
            </div>
          }
        </ng-template>
      </ui-data-table>
    }
    @if (edit(); as e) {
      <app-course-form-dialog [course]="e.course" (saved)="saved()" (closed)="edit.set(null)" />
    }
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CatalogPage implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly toast = inject(UiToastService);
  private readonly features = inject(DevelopmentFeatures);

  protected readonly directions = DIRECTIONS;
  protected readonly hours = hoursLabel;
  protected readonly rows = signal<LearningCourseDto[]>([]);
  protected readonly next = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly off = signal(false);
  protected readonly edit = signal<{ course: LearningCourseDto | null } | null>(null);
  protected readonly query = signal('');
  private readonly filters = signal<Record<string, string>>({ direction: '', source: '', status: 'active' });
  protected readonly canManage = computed(() => this.auth.hasPermission(PERMISSIONS.learningCatalogManage));

  protected readonly columns = computed<UiColumn[]>(() => [
    { key: 'title', header: this.i18n.translate('development.catalog.columns.title') },
    { key: 'direction', header: this.i18n.translate('development.catalog.columns.direction'), width: '150px' },
    { key: 'format', header: this.i18n.translate('development.catalog.columns.format'), width: '120px' },
    { key: 'hours', header: this.i18n.translate('development.catalog.columns.hours'), width: '90px' },
    { key: 'status', header: this.i18n.translate('development.catalog.columns.status'), width: '110px' },
    ...(this.canManage() ? [{ key: 'actions', header: '', width: '230px' }] : []),
  ]);

  ngOnInit(): void { this.load(true); }

  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    this.loading.set(true);
    const f = this.filters();
    this.api.listLearningCourses({
      ...(this.query().trim() ? { q: this.query().trim() } : {}), ...(f['direction'] ? { direction: f['direction'] } : {}),
      ...(f['source'] ? { source: f['source'] } : {}), status: f['status'] || 'active', ...(!reset && this.next() ? { cursor: this.next()! } : {}),
    }, quiet()).subscribe({
      next: (p) => { this.rows.update((r) => (reset ? p.items : [...r, ...p.items])); this.next.set(p.nextCursor); this.loading.set(false); },
      error: (e) => {
        this.loading.set(false);
        if (e instanceof HttpErrorResponse && e.status === 404) { this.off.set(true); this.features.markOff(); }
      },
    });
  }

  protected set(key: string, value: string): void { this.filters.update((f) => ({ ...f, [key]: value })); this.load(true); }
  protected setQuery(v: string): void { if (v === this.query()) return; this.query.set(v); this.load(true); }
  protected saved(): void { this.edit.set(null); this.load(true); }

  protected toggleArchive(c: LearningCourseDto): void {
    const call = c.status === 'active' ? this.api.archiveLearningCourse({ id: c.id }) : this.api.restoreLearningCourse({ id: c.id });
    call.subscribe(() => {
      this.toast.success(this.i18n.translate(c.status === 'active' ? 'development.catalog.archived' : 'development.catalog.restored'));
      this.load(true);
    });
  }
}
