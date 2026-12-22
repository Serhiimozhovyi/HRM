import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningProgramDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { ADMIN_STYLES, PagedList, quiet } from '../admin/admin-common';
import { AdminProblem } from '../admin/admin-parts';
import { EnrolForm } from './enrol-form';
import { ProgramForm } from './program-form';
import { ProgramPanel } from './program-panel';

/** «Програми»: набори курсів, які призначають разом. Склад веде `program.manage`, людей записує `assignment.manage`. */
@Component({
  selector: 'app-programs',
  imports: [TranslocoPipe, UiButton, UiDataTable, UiCell, UiEmptyState, AdminProblem, ProgramForm, ProgramPanel, EnrolForm],
  template: `
    <div class="ui-filters">
      <input type="search" [placeholder]="'devAdmin.program.search' | transloco" [attr.aria-label]="'devAdmin.program.search' | transloco" [value]="ls.v('q')" (change)="set({ q: $any($event.target).value.trim() })" data-test="programs-q" />
      <div class="ui-seg" role="group" [attr.aria-label]="'devAdmin.status' | transloco">
        <button type="button" [attr.aria-pressed]="!archived()" (click)="set({ status: '' })">{{ 'devAdmin.program.active' | transloco }}</button>
        <button type="button" [attr.aria-pressed]="archived()" (click)="set({ status: 'archived' })" data-test="programs-archived">{{ 'devAdmin.program.archived' | transloco }}</button>
      </div>
      @if (canManage) { <button uiButton variant="primary" class="push" type="button" (click)="form.set('new')" data-test="program-create">{{ 'devAdmin.program.create' | transloco }}</button> }
    </div>
    @if (list.problem(); as p) { <app-admin-problem [kind]="p" [list]="list" /> }
    @else if (list.loaded() && list.rows().length === 0) {
      @let plain = !ls.v('q') && !archived();
      <ui-empty-state icon="list-checks" [title]="(plain ? 'devAdmin.program.empty' : 'app.nothingFound') | transloco" [description]="(plain ? 'devAdmin.program.emptyText' : 'app.nothingFoundText') | transloco" data-test="programs-empty" />
    } @else {
      <ui-data-table [columns]="columns" [rows]="list.rows()" [caption]="'devAdmin.tab.programs' | transloco" [loading]="list.loading()" [hasMore]="!!list.cursor()" [clickable]="true"
                     rowKey="id" [activeKey]="selected()?.id ?? null" (loadMore)="list.load(true)" (rowActivate)="selected.set($event)">
        <ng-template uiCell="courses" let-row>{{ row.courses.length }}</ng-template>
      </ui-data-table>
    }
    @if (selected(); as p) {
      @if (form() === null) { <app-program-panel [program]="p" (closed)="selected.set(null)" (edit)="form.set('edit')" (enrol)="form.set('enrol')" (moved)="refresh()" /> }
      @if (form() === 'edit') { <app-program-form [program]="p" (closed)="form.set(null)" (saved)="refresh()" /> }
      @if (form() === 'enrol') { <app-enrol-form [program]="p" (closed)="form.set(null)" (saved)="form.set(null); list.load()" /> }
    }
    @if (form() === 'new') { <app-program-form (closed)="form.set(null)" (saved)="refresh()" /> }
  `,
  styles: ADMIN_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Programs {
  private readonly api = inject(DevelopmentService);
  private readonly i18n = inject(TranslocoService);
  protected readonly ls = listState('dev-programs');
  protected readonly canManage = inject(AuthService).hasPermission(PERMISSIONS.learningProgramManage);
  protected readonly archived = computed(() => this.ls.v('status') === 'archived');
  protected readonly columns: UiColumn[] = ['title', 'description', 'courses', 'activeEnrolments'].map((key) => ({ key, header: this.i18n.translate(`devAdmin.program.col.${key}`) }));
  protected readonly selected = signal<LearningProgramDto | null>(null);
  protected readonly form = signal<'new' | 'edit' | 'enrol' | null>(null);
  protected readonly list = new PagedList<LearningProgramDto>((cursor) => this.api.listLearningPrograms({ q: this.ls.v('q') || undefined, status: this.ls.v('status') || undefined, cursor }, quiet()), this.ls);

  constructor() { this.list.load(); }

  protected set(patch: Record<string, string>): void { void this.ls.set(patch); this.list.load(); }
  protected refresh(): void { this.form.set(null); this.selected.set(null); this.list.load(); }
}
