import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { Observable } from 'rxjs';
import { ExitCardDto, ExitReferenceDto, FilesService, OffboardingService, OnboardingService, TaskDto } from 'api';
import { UiButton, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ONBOARDING_STYLES, TASK_STATUS_TONE, num } from '../common';
import { CompleteDialog } from '../dialogs/complete-dialog';
import { DocumentDialog } from '../dialogs/document-dialog';
import { ReasonDialog } from '../dialogs/reason-dialog';
import { ExitTaskDialog } from './dialogs/exit-task-dialog';
import { EXIT_ACTIVE } from './offboarding-common';

type Grouping = 'phase' | 'executor';
type Dialog =
  | { kind: 'complete'; task: TaskDto }
  | { kind: 'document'; task: TaskDto }
  | { kind: 'reject'; task: TaskDto }
  | { kind: 'skip'; task: TaskDto }
  | { kind: 'form'; task: TaskDto | null }
  | { kind: 'remind' };

/**
 * Вкладка «Обхідний лист»: пункти за фазами (до останнього дня, в останній день, після) або за виконавцями, строки, статуси, погодження, «не потрібно».
 * Дії над пунктами — спільні ендпоінти задач (`/onboarding/tasks/{id}/…`), додавання — у справі звільнення.
 */
@Component({
  selector: 'app-exit-plan',
  imports: [TranslocoPipe, UiButton, UiIcon, UiStatusBadge, HasPermissionDirective, KyivDatePipe, CompleteDialog, DocumentDialog, ReasonDialog, ExitTaskDialog],
  template: `
    <div class="row head">
      <div class="seg" role="group" [attr.aria-label]="'onboarding.plan.group' | transloco">
        <button type="button" [attr.aria-pressed]="grouping() === 'phase'" (click)="grouping.set('phase')" data-test="group-phase">{{ 'onboarding.plan.byPhase' | transloco }}</button>
        <button type="button" [attr.aria-pressed]="grouping() === 'executor'" (click)="grouping.set('executor')" data-test="group-executor">{{ 'onboarding.plan.byExecutor' | transloco }}</button>
      </div>
      <span class="ui-mute" data-test="plan-progress">{{ 'onboarding.plan.progress' | transloco: { done: card().tasksDone, total: card().tasksTotal } }}</span>
      <span class="grow"></span>
      @if (editable() && card().canManage && openCount() > 0) {
        <button uiButton size="sm" type="button" [disabled]="busy()" (click)="dialog.set({ kind: 'remind' })" data-test="remind"><ui-icon name="bell" [size]="14" /> {{ 'offboarding.remind.do' | transloco }}</button>
      }
      @if (editable() && card().canEditPlan && reference()) {
        <button *hasPermission="perms.onboardingPlanEdit" uiButton size="sm" variant="primary" type="button" (click)="dialog.set({ kind: 'form', task: null })" data-test="task-add">
          <ui-icon name="plus" [size]="14" /> {{ 'onboarding.plan.add' | transloco }}
        </button>
      }
    </div>

    @for (g of groups(); track g.key) {
      <section class="card group" [attr.data-test]="'group-' + g.key">
        <h2>{{ g.label }} <span class="chip">{{ g.tasks.length }}</span></h2>
        @for (t of g.tasks; track t.id) {
          <article class="task" [class.closed]="isClosed(t)" [attr.data-test]="'task-' + t.category" [attr.data-status]="t.status">
            <div class="main">
              <div class="title">
                <strong>{{ t.title }}</strong>
                @if (t.requiresApproval) { <span class="chip">{{ 'onboarding.task.requiresApproval' | transloco }}</span> }
                @if (t.manual) { <span class="chip">{{ 'onboarding.task.manual' | transloco }}</span> }
                @if (t.documentRequired && !isClosed(t)) { <span class="chip" data-test="task-document-required">{{ 'onboarding.document.required' | transloco }}</span> }
                @if (t.paperOriginal) { <span class="chip" data-test="task-paper">{{ 'onboarding.document.paperShort' | transloco }}</span> }
              </div>
              @if (t.description) { <div class="ui-mute">{{ t.description }}</div> }
              <div class="meta ui-mute">
                {{ executor(t) }}
                @if (t.dueDate) { · {{ 'onboarding.task.due' | transloco }} <span class="ui-mono">{{ t.dueDate | kyivDate }}</span> }
                @if (t.status === 'done' && t.doneAt) {
                  · {{ 'onboarding.task.doneBy' | transloco: { name: t.doneByName ?? '—' } }} <span class="ui-mono">{{ t.doneAt | kyivDate: true }}</span>
                }
                @if (t.approvedAt) { · {{ 'onboarding.task.approvedAt' | transloco }} <span class="ui-mono">{{ t.approvedAt | kyivDate }}</span> }
              </div>
              @if (t.comment) { <div class="comment">{{ t.comment }}</div> }
              @if (t.fileId) { <button type="button" class="link" (click)="download(t)" data-test="task-file">{{ 'onboarding.task.file' | transloco }}</button> }
            </div>
            <div class="side">
              @if (t.documentMissing) { <ui-status-badge tone="warn" data-test="task-document-missing">{{ 'onboarding.document.missing' | transloco }}</ui-status-badge> }
              @if (t.overdue) { <ui-status-badge tone="bad">{{ 'onboarding.overdue' | transloco }}</ui-status-badge> }
              <ui-status-badge [tone]="tone(t.status)">{{ 'onboarding.taskStatus.' + t.status | transloco }}</ui-status-badge>
              <div class="actions">
                @if (t.status === 'pending_approval' && card().canApprove) {
                  <button *hasPermission="perms.onboardingTaskApprove" uiButton size="sm" variant="primary" type="button" [disabled]="busy()" (click)="approve(t)" data-test="task-approve">{{ 'onboarding.task.approve' | transloco }}</button>
                  <button *hasPermission="perms.onboardingTaskApprove" uiButton size="sm" variant="danger" type="button" [disabled]="busy()" (click)="dialog.set({ kind: 'reject', task: t })" data-test="task-reject">{{ 'onboarding.task.reject' | transloco }}</button>
                }
                @if (t.documentMissing && card().canManage && card().status !== 'cancelled') {
                  <button *hasPermission="perms.onboardingTaskComplete" uiButton size="sm" type="button" (click)="dialog.set({ kind: 'document', task: t })" data-test="task-document-add">{{ 'onboarding.document.add' | transloco }}</button>
                }
                @if (t.status === 'open' && editable() && canComplete(t)) {
                  <button uiButton size="sm" type="button" (click)="dialog.set({ kind: 'complete', task: t })" data-test="task-complete">{{ 'onboarding.task.complete' | transloco }}</button>
                }
                @if (editable() && card().canEditPlan && reference() && (t.status === 'open' || t.status === 'pending_approval')) {
                  <button *hasPermission="perms.onboardingPlanEdit" uiButton size="sm" variant="ghost" type="button" (click)="dialog.set({ kind: 'form', task: t })" data-test="task-edit">{{ 'onboarding.task.edit' | transloco }}</button>
                  <button *hasPermission="perms.onboardingPlanEdit" uiButton size="sm" variant="ghost" type="button" (click)="dialog.set({ kind: 'skip', task: t })" data-test="task-skip">{{ 'onboarding.task.skip' | transloco }}</button>
                }
              </div>
            </div>
          </article>
        }
      </section>
    } @empty {
      <p class="ui-mute">{{ 'onboarding.plan.empty' | transloco }}</p>
    }

    @if (dialog(); as d) {
      @switch (d.kind) {
        @case ('complete') {
          <app-complete-dialog [taskId]="d.task.id" [title]="d.task.title" [category]="d.task.category" [documentRequired]="d.task.documentRequired" (done)="finish('onboarding.task.completed')" (closed)="dialog.set(null)" />
        }
        @case ('document') {
          <app-document-dialog [taskId]="d.task.id" [title]="d.task.title" (done)="finish('onboarding.document.saved')" (closed)="dialog.set(null)" />
        }
        @case ('reject') {
          <app-reason-dialog [title]="'onboarding.task.rejectTitle' | transloco" [label]="'onboarding.task.rejectReason' | transloco"
                             [confirmLabel]="'onboarding.task.reject' | transloco" [danger]="true" (confirmed)="reject(d.task, $event)" (closed)="dialog.set(null)" />
        }
        @case ('skip') {
          <app-reason-dialog [title]="'onboarding.task.skipTitle' | transloco" [message]="'offboarding.task.skipText' | transloco: { title: d.task.title }"
                             [withText]="false" [confirmLabel]="'onboarding.task.skip' | transloco" (confirmed)="skip(d.task)" (closed)="dialog.set(null)" />
        }
        @case ('remind') {
          <app-reason-dialog [title]="'offboarding.remind.title' | transloco" [message]="'offboarding.remind.text' | transloco: { n: openCount() }"
                             [withText]="false" [confirmLabel]="'offboarding.remind.do' | transloco" (confirmed)="remind()" (closed)="dialog.set(null)" />
        }
        @case ('form') {
          @if (reference(); as ref) {
            <app-exit-task-dialog [caseId]="card().id" [reference]="ref" [task]="d.task" (saved)="finish('onboarding.task.saved')" (closed)="dialog.set(null)" />
          }
        }
      }
    }
  `,
  styles: `${ONBOARDING_STYLES}
    .head { margin-bottom: 12px; }
    .group { margin-bottom: 12px; }
    .seg { display: inline-flex; border: 1px solid var(--ui-line-2); border-radius: 7px; overflow: hidden; }
    .seg button { border: 0; background: var(--ui-bg); padding: 5px 12px; font: 500 12px var(--ui-sans); cursor: pointer; color: var(--ui-ink-2); }
    .seg button[aria-pressed='true'] { background: var(--ui-acc-2); color: var(--ui-acc); }
    .task { display: flex; gap: 16px; justify-content: space-between; padding: 10px 0; border-top: 1px solid var(--ui-line); }
    .task:first-of-type { border-top: 0; }
    .task.closed .title strong { color: var(--ui-mute); text-decoration: line-through; }
    .main { display: flex; flex-direction: column; gap: 3px; min-width: 0; }
    .title { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    .meta { font-size: 12px; }
    .comment { font-size: 12px; background: var(--ui-bg-2); border-radius: 6px; padding: 4px 8px; }
    .side { display: flex; flex-direction: column; gap: 6px; align-items: flex-end; flex-shrink: 0; }
    .actions { display: flex; gap: 6px; flex-wrap: wrap; justify-content: flex-end; }
    .link { border: 0; background: none; color: var(--ui-acc); cursor: pointer; padding: 0; font: 12px var(--ui-sans); text-align: left; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitPlan {
  readonly card = input.required<ExitCardDto>();
  readonly reference = input<ExitReferenceDto | null>(null);
  readonly changed = output<void>();

  private readonly api = inject(OnboardingService);
  private readonly offboarding = inject(OffboardingService);
  private readonly auth = inject(AuthService);
  private readonly files = inject(FilesService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly perms = PERMISSIONS;

  protected readonly grouping = signal<Grouping>('phase');
  protected readonly dialog = signal<Dialog | null>(null);
  protected readonly busy = signal(false);
  protected readonly openCount = computed(() => this.card().tasks.filter((t) => t.status === 'open').length);
  protected readonly editable = computed(() => EXIT_ACTIVE.includes(this.card().status));

  protected readonly groups = computed(() => {
    const tasks = this.card().tasks;
    const t = (k: string) => this.i18n.translate(k);
    if (this.grouping() === 'phase') {
      return ['before_last_day', 'last_day', 'after_last_day']
        .map((p) => ({ key: p, label: t(`offboarding.phase.${p}`), tasks: tasks.filter((x) => x.phase === p) }))
        .filter((g) => g.tasks.length > 0);
    }
    const key = (x: TaskDto) => (x.assigneeKind === 'role' ? `role:${x.assigneeRole}` : x.assigneeKind);
    return [...new Set(tasks.map(key))].map((k) => ({
      key: k.replace(':', '-'),
      label: k.startsWith('role:') ? t(`onboarding.role.${k.slice(5)}`) : t(`offboarding.assigneeKind.${k}`),
      tasks: tasks.filter((x) => key(x) === k),
    }));
  });

  /**
   * «Виконано» на картці: кадровик закриває пункти кадровика, керівник справи — свої, HRBP — пункт exit interview; ІТ й АГВ — з «Моїх задач»,
   * працівник — з «Мого виходу». Остаточно вирішує бекенд.
   */
  protected canComplete(t: TaskDto): boolean {
    if (!this.auth.hasPermission(PERMISSIONS.onboardingTaskComplete)) return false;
    const c = this.card();
    if (t.assigneeKind === 'manager') return c.canApprove;
    if (t.assigneeKind === 'role' && t.assigneeRole === 'hr_admin') return c.canManage;
    if (t.assigneeKind === 'role' && t.assigneeRole === 'hrbp') return c.canReadInterview;
    return false;
  }

  protected tone = (s: string) => TASK_STATUS_TONE[s] ?? 'neutral';
  protected isClosed = (t: TaskDto) => ['done', 'not_needed', 'cancelled'].includes(t.status);
  protected readonly n = num;

  protected executor(t: TaskDto): string {
    const base = t.assigneeKind === 'role' ? this.i18n.translate(`onboarding.role.${t.assigneeRole}`) : this.i18n.translate(`offboarding.assigneeKind.${t.assigneeKind}`);
    return t.assigneeName && t.assigneeKind !== 'role' ? `${base}: ${t.assigneeName}` : base;
  }

  protected finish(doneKey: string): void {
    this.dialog.set(null);
    this.toast.success(this.i18n.translate(doneKey));
    this.changed.emit();
  }

  private run(call: Observable<unknown>, doneKey: string): void {
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({ next: () => { this.busy.set(false); this.finish(doneKey); }, error: () => { this.busy.set(false); this.changed.emit(); } });
  }

  protected approve(t: TaskDto): void { this.run(this.api.approveOnboardingTask({ id: t.id }), 'onboarding.task.approved'); }
  protected reject(t: TaskDto, comment: string): void { this.run(this.api.rejectOnboardingTask({ id: t.id, body: { comment } }), 'onboarding.task.rejected'); }
  protected skip(t: TaskDto): void { this.run(this.api.skipOnboardingTask({ id: t.id }), 'onboarding.task.skipped'); }

  protected download(t: TaskDto): void {
    if (!t.fileId) return;
    this.files.getFile({ id: t.fileId }).subscribe((body) => {
      const url = URL.createObjectURL(body as unknown as Blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = `${t.title}`;
      a.click();
      URL.revokeObjectURL(url);
    });
  }

  /** Одне повідомлення кожному виконавцю з відкритими пунктами. Частоту обмежує сервер: його пояснення показує загальний обробник помилок. */
  protected remind(): void {
    this.dialog.set(null);
    if (this.busy()) return;
    this.busy.set(true);
    this.offboarding.remindExitAssignees({ id: this.card().id, 'Idempotency-Key': crypto.randomUUID(), body: { taskIds: null } }).subscribe({
      next: (r) => {
        this.busy.set(false);
        const skipped = num(r.skippedNoRecipient);
        if (num(r.assigneesReminded) > 0) this.toast.success(this.i18n.translate('offboarding.remind.done', { people: num(r.recipients), tasks: num(r.tasksReminded) }));
        if (skipped > 0) this.toast.error(this.i18n.translate('offboarding.remind.skipped', { n: skipped }));
        this.changed.emit();
      },
      error: () => this.busy.set(false),
    });
  }
}
