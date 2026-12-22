import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningProgramDto, LearningProgramEnrolmentDto } from 'api';
import { UiButton, UiDialog, UiDrawer, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ADMIN_STYLES, PagedList, errorTitle, isStale, quiet } from '../admin/admin-common';
import { AdminProblem } from '../admin/admin-parts';

/** Програма: склад курсів, дії й записані люди з прогресом. Скасування запису знімає лише незавершені курси. */
@Component({
  selector: 'app-program-panel',
  imports: [TranslocoPipe, KyivDatePipe, UiDrawer, UiButton, UiStatusBadge, UiDialog, AdminProblem],
  template: `
    @let p = program();
    <ui-drawer [title]="p.title" [subtitle]="p.status === 'archived' ? ('devAdmin.program.archivedNote' | transloco) : null" [width]="760" (closed)="closed.emit()">
      @if (p.description) { <p class="pre">{{ p.description }}</p> }
      <h3>{{ 'devAdmin.program.courses' | transloco }}</h3>
      <ol data-test="program-courses">
        @for (c of p.courses; track c.courseId) {
          <li>{{ c.title }} <span class="ui-mute">{{ 'devAdmin.kind.' + c.kind | transloco }}{{ c.dueDays === null ? '' : ', ' + ('devAdmin.program.within' | transloco: { n: c.dueDays }) }}</span>
            @if (c.courseStatus === 'archived') { <ui-status-badge tone="warn">{{ 'devAdmin.program.courseArchived' | transloco }}</ui-status-badge> }</li>
        }
      </ol>
      @if (canAssign) {
        <div class="row"><h3>{{ 'devAdmin.enrolment.people' | transloco }}</h3>
          <select class="push" [attr.aria-label]="'devAdmin.status' | transloco" (change)="status.set($any($event.target).value); list.load()" data-test="enrolment-status">
            @for (s of ['active', 'completed', 'cancelled', '']; track s) { <option [value]="s" [selected]="s === status()">{{ (s ? 'devAdmin.enrolment.st.' + s : 'devAdmin.anyStatus') | transloco }}</option> }
          </select></div>
        @if (list.problem(); as k) { <app-admin-problem [kind]="k" [list]="list" /> }
        @else if (list.loaded() && !list.rows().length) { <p class="note" data-test="enrolments-empty">{{ 'devAdmin.enrolment.empty' | transloco }}</p> }
        @else {
          <table data-test="enrolments">
            <thead><tr>@for (h of ['person', 'department', 'startedOn', 'progress', 'status', 'source']; track h) { <th scope="col">{{ 'devAdmin.enrolment.col.' + h | transloco }}</th> }<th><span class="ui-sr-only">{{ 'devAdmin.actions' | transloco }}</span></th></tr></thead>
            <tbody>
              @for (e of list.rows(); track e.id) {
                <tr>
                  <td>{{ e.personName }}</td><td>{{ e.departmentName }}</td><td>{{ e.startedOn | kyivDate }}</td><td>{{ 'devAdmin.enrolment.progress' | transloco: { done: e.mandatoryDone, total: e.mandatoryTotal } }}</td>
                  <td><ui-status-badge [tone]="e.status === 'completed' ? 'ok' : e.status === 'active' ? 'accent' : 'neutral'">{{ 'devAdmin.enrolment.st.' + e.status | transloco }}</ui-status-badge></td>
                  <td>{{ 'devAdmin.enrolment.src.' + e.source | transloco }}</td>
                  <td>@if (e.status === 'active') { <button uiButton variant="ghost" size="sm" type="button" (click)="cancelling.set(e)" [attr.aria-label]="('devAdmin.enrolment.cancel' | transloco) + ': ' + e.personName" data-test="enrolment-cancel">{{ 'devAdmin.enrolment.cancel' | transloco }}</button> }</td>
                </tr>
              }
            </tbody>
          </table>
          @if (list.cursor()) { <button uiButton type="button" [disabled]="list.loading()" (click)="list.load(true)">{{ 'devAdmin.more' | transloco }}</button> }
        }
      }
      <div uiDrawerActions class="row">
        @if (p.status === 'active') {
          @if (canAssign) { <button uiButton variant="primary" type="button" (click)="enrol.emit()" data-test="program-enrol">{{ 'devAdmin.enrolment.open' | transloco }}</button> }
          @if (canManage) {
            <button uiButton type="button" (click)="edit.emit()" data-test="program-edit">{{ 'devAdmin.edit' | transloco }}</button>
            <button uiButton variant="ghost" type="button" (click)="archiving.set(true)" data-test="program-archive">{{ 'devAdmin.archive' | transloco }}</button>
          }
        } @else if (canManage) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="move(false)" data-test="program-restore">{{ 'devAdmin.restore' | transloco }}</button> }
      </div>
    </ui-drawer>
    @if (archiving()) {
      <ui-dialog [title]="'devAdmin.program.archiveTitle' | transloco" (closed)="archiving.set(false)">
        <p>{{ 'devAdmin.program.archiveText' | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="archiving.set(false)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy()" (click)="move(true)" data-test="program-archive-yes">{{ 'devAdmin.archive' | transloco }}</button>
      </ui-dialog>
    }
    @if (cancelling(); as e) {
      <ui-dialog [title]="'devAdmin.enrolment.cancelTitle' | transloco" (closed)="cancelling.set(null)">
        <p>{{ 'devAdmin.enrolment.cancelText' | transloco: { person: e.personName } }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="cancelling.set(null)">{{ 'app.back' | transloco }}</button>
        <button uiDialogActions uiButton variant="danger" type="button" [disabled]="busy()" (click)="cancel(e)" data-test="enrolment-cancel-yes">{{ 'devAdmin.enrolment.cancel' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: [ADMIN_STYLES, `.pre { white-space: pre-line; font-size: 13px; } ol { margin: 0; padding-left: 20px; font-size: 13px; } li { padding: 3px 0; }
    table { border-collapse: collapse; font-size: 13px; } th, td { text-align: left; padding: 6px 8px 6px 0; border-bottom: 1px solid var(--ui-line); } th { color: var(--ui-mute); font-weight: 500; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProgramPanel implements OnInit {
  readonly program = input.required<LearningProgramDto>();
  readonly closed = output<void>();
  readonly edit = output<void>();
  readonly enrol = output<void>();
  /** Програму перенесено в архів чи відновлено. */
  readonly moved = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly canManage = this.auth.hasPermission(PERMISSIONS.learningProgramManage);
  protected readonly canAssign = this.auth.hasPermission(PERMISSIONS.learningAssignmentManage);
  protected readonly status = signal('active');
  protected readonly archiving = signal(false);
  protected readonly cancelling = signal<LearningProgramEnrolmentDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly list = new PagedList<LearningProgramEnrolmentDto>((cursor) => this.api.listLearningProgramEnrolments({ programId: this.program().id, status: this.status() || undefined, cursor }, quiet()));

  ngOnInit(): void { if (this.canAssign) this.list.load(); }

  protected move(archive: boolean): void {
    if (this.busy()) return;
    this.busy.set(true);
    const id = this.program().id;
    (archive ? this.api.archiveLearningProgram({ id }) : this.api.restoreLearningProgram({ id })).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate(archive ? 'devAdmin.archived' : 'devAdmin.restored')); this.moved.emit(); },
      error: () => { this.busy.set(false); this.moved.emit(); },
    });
  }

  protected cancel(e: LearningProgramEnrolmentDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    const settle = () => { this.busy.set(false); this.cancelling.set(null); this.list.load(); };
    this.api.cancelLearningProgramEnrolment({ id: e.id, body: { version: e.version } }, quiet()).subscribe({
      next: () => { settle(); this.toast.success(this.i18n.translate('devAdmin.enrolment.cancelled')); },
      error: (err: unknown) => { settle(); this.toast.error(isStale(err) ? this.i18n.translate('devAdmin.stale') : errorTitle(err) ?? this.i18n.translate('devAdmin.failed')); },
    });
  }
}
