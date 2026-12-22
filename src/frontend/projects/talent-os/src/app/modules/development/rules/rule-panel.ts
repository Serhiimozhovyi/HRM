import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningRuleApplicationDto, LearningRuleDto } from 'api';
import { UiButton, UiDialog, UiDrawer, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ADMIN_STYLES, AdminDepartment, PagedList, errorTitle, isStale, quiet } from '../admin/admin-common';
import { AdminProblem } from '../admin/admin-parts';
import { proposesOnly, ruleText } from './rule-text';

export const RULE_TONE: Record<string, 'neutral' | 'ok' | 'warn'> = { draft: 'neutral', active: 'ok', paused: 'warn', archived: 'neutral' };
const OUTCOMES = ['assigned', 'enrolled', 'skipped_existing', 'skipped_completed', 'skipped_inactive', 'skipped_stale', 'skipped_excluded', 'skipped_target_archived'];

/** Правило: що воно робить, запуск, пауза, архів і журнал спрацювань із результатом для кожної людини. */
@Component({
  selector: 'app-rule-panel',
  imports: [TranslocoPipe, RouterLink, KyivDatePipe, UiDrawer, UiButton, UiStatusBadge, UiDialog, AdminProblem],
  template: `
    @let r = rule();
    <ui-drawer [title]="r.title" [width]="720" (closed)="closed.emit()">
      <ui-status-badge uiDrawerHead [tone]="tone[r.status] ?? 'neutral'">{{ 'devAdmin.rule.st.' + r.status | transloco }}</ui-status-badge>
      <p data-test="rule-words">{{ say() }}</p>
      @if (r.status === 'draft') { <p class="note">{{ 'devAdmin.rule.draftNote' | transloco }}</p> }
      @if (r.status === 'paused') { <p class="note">{{ (proposes() ? 'devAdmin.rule.proposeMove.pause' : 'devAdmin.rule.pausedNote') | transloco }}</p> }
      @if (r.activatedAt) { <p class="note">{{ 'devAdmin.rule.since' | transloco: { at: (r.activatedAt | kyivDate: true) } }}</p> }
      @if (proposes()) {
        <p class="note" data-test="rule-proposes">{{ 'devAdmin.rule.proposeNote' | transloco }} @if (reserve) { <a routerLink="/development/reserve" [queryParams]="{ tab: 'proposals' }">{{ 'devAdmin.rule.proposeLink' | transloco }}</a> }</p>
      } @else {
      <div class="row"><h3>{{ 'devAdmin.rule.log' | transloco }}</h3>
        <select class="push" [attr.aria-label]="'devAdmin.rule.outcome.label' | transloco" (change)="outcome.set($any($event.target).value); list.load()" data-test="rule-outcome">
          <option value="">{{ 'devAdmin.rule.outcome.any' | transloco }}</option>
          @for (o of outcomes; track o) { <option [value]="o" [selected]="o === outcome()">{{ 'devAdmin.rule.outcome.' + o | transloco }}</option> }
        </select></div>
      @if (list.problem(); as k) { <app-admin-problem [kind]="k" [list]="list" /> }
      @else if (list.loaded() && !list.rows().length) { <p class="note" data-test="rule-log-empty">{{ 'devAdmin.rule.logEmpty' | transloco }}</p> }
      @else {
        <table data-test="rule-log">
          <thead><tr>@for (h of ['person', 'occurredOn', 'outcome', 'at']; track h) { <th scope="col">{{ 'devAdmin.rule.logCol.' + h | transloco }}</th> }</tr></thead>
          <tbody>@for (a of list.rows(); track a.triggerEventId) {
            <tr><td>{{ a.person.name ?? '…' }}</td><td>{{ a.occurredOn | kyivDate }}</td><td>{{ 'devAdmin.rule.outcome.' + a.outcome | transloco }}</td><td>{{ a.at | kyivDate: true }}</td></tr>
          }</tbody>
        </table>
        @if (list.cursor()) { <button uiButton type="button" [disabled]="list.loading()" (click)="list.load(true)">{{ 'devAdmin.more' | transloco }}</button> }
      }
      }
      @if (error()) { <p class="err" role="alert" data-test="rule-move-error">{{ error() }}</p> }
      <div uiDrawerActions class="row">
        @if (r.status !== 'archived') {
          @if (r.status === 'active') { <button uiButton type="button" (click)="asking.set('pause')" data-test="rule-pause">{{ 'devAdmin.rule.move.pause.yes' | transloco }}</button> }
          @else { <button uiButton variant="primary" type="button" (click)="asking.set('activate')" data-test="rule-activate">{{ 'devAdmin.rule.move.activate.yes' | transloco }}</button> }
          <button uiButton type="button" (click)="edit.emit()" data-test="rule-edit">{{ 'devAdmin.edit' | transloco }}</button>
          <button uiButton variant="ghost" type="button" (click)="asking.set('archive')" data-test="rule-archive">{{ 'devAdmin.archive' | transloco }}</button>
        }
      </div>
    </ui-drawer>
    @if (asking(); as m) {
      <ui-dialog [title]="'devAdmin.rule.move.' + m + '.title' | transloco" (closed)="asking.set(null)">
        @if (m === 'activate') { <p>{{ say() }}</p> }
        <p>{{ (proposes() && m !== 'archive' ? 'devAdmin.rule.proposeMove.' + m : 'devAdmin.rule.move.' + m + '.text') | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="asking.set(null)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy()" (click)="move(m)" data-test="rule-move-yes">{{ 'devAdmin.rule.move.' + m + '.yes' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: [ADMIN_STYLES, `table { border-collapse: collapse; font-size: 13px; } th, td { text-align: left; padding: 6px 8px 6px 0; border-bottom: 1px solid var(--ui-line); } th { color: var(--ui-mute); font-weight: 500; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RulePanel implements OnInit {
  readonly rule = input.required<LearningRuleDto>();
  readonly departments = input<readonly AdminDepartment[]>([]);
  readonly closed = output<void>();
  readonly edit = output<void>();
  readonly changed = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly tone = RULE_TONE;
  protected readonly outcomes = OUTCOMES;
  protected readonly outcome = signal('');
  protected readonly asking = signal<'activate' | 'pause' | 'archive' | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly proposes = computed(() => proposesOnly(this.rule().trigger));
  protected readonly reserve = [PERMISSIONS.learningReserveManage, PERMISSIONS.learningAssignmentManage].every((p) => inject(AuthService).hasPermission(p));
  protected readonly say = computed(() => ruleText(this.i18n, this.rule(), this.departments()));
  protected readonly list = new PagedList<LearningRuleApplicationDto>((cursor) => this.api.listLearningRuleApplications({ id: this.rule().id, outcome: this.outcome() || undefined, cursor }, quiet()));

  ngOnInit(): void { if (!this.proposes()) this.list.load(); }

  protected move(to: 'activate' | 'pause' | 'archive'): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const p = { id: this.rule().id, body: { version: this.rule().version } };
    ({ activate: () => this.api.activateLearningRule(p, quiet()), pause: () => this.api.pauseLearningRule(p, quiet()), archive: () => this.api.archiveLearningRule(p, quiet()) })[to]().subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate(`devAdmin.rule.move.${to}.done`)); this.changed.emit(); },
      error: (e: unknown) => {
        this.busy.set(false);
        this.asking.set(null);
        if (isStale(e)) { this.toast.error(this.i18n.translate('devAdmin.stale')); this.changed.emit(); return; }
        this.error.set(errorTitle(e) ?? this.i18n.translate('devAdmin.failed'));
      },
    });
  }
}
