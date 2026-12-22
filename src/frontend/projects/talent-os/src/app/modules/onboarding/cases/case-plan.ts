import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { Observable } from 'rxjs';
import { CaseCardDto, FilesService, OnboardingService, TaskDto, TemplateDto } from 'api';
import { UiButton, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ACTIVE_CASE, ONBOARDING_STYLES, TASK_STATUS_TONE, num } from '../common';
import { CompleteDialog } from '../dialogs/complete-dialog';
import { DocumentDialog } from '../dialogs/document-dialog';
import { ReasonDialog } from '../dialogs/reason-dialog';
import { TaskFormDialog } from '../dialogs/task-form-dialog';
import { OnboardingFeatures } from '../onboarding-features';

type Grouping = 'phase' | 'executor';
type Dialog =
  | { kind: 'complete'; task: TaskDto }
  | { kind: 'document'; task: TaskDto }
  | { kind: 'reject'; task: TaskDto }
  | { kind: 'skip'; task: TaskDto }
  | { kind: 'form'; task: TaskDto | null };

/** Вкладка «План»: задачі за фазами або за виконавцями, строки, статуси, погодження, «не потрібно», додати й змінити пункт. */
@Component({
  selector: 'app-case-plan',
  imports: [TranslocoPipe, UiButton, UiIcon, UiStatusBadge, HasPermissionDirective, KyivDatePipe, CompleteDialog, DocumentDialog, ReasonDialog, TaskFormDialog],
  template: `
    <div class="row head">
      <div class="seg" role="group" [attr.aria-label]="'onboarding.plan.group' | transloco">
        <button type="button" [attr.aria-pressed]="grouping() === 'phase'" (click)="grouping.set('phase')" data-test="group-phase">{{ 'onboarding.plan.byPhase' | transloco }}</button>
        <button type="button" [attr.aria-pressed]="grouping() === 'executor'" (click)="grouping.set('executor')" data-test="group-executor">{{ 'onboarding.plan.byExecutor' | transloco }}</button>
      </div>
      <span class="ui-mute">{{ 'onboarding.plan.progress' | transloco: { done: card().tasksDone, total: card().tasksTotal } }}</span>
      <span class="grow"></span>
      @if (canApplyTemplate()) {
        <select [attr.aria-label]="'onboarding.plan.template' | transloco" (change)="pendingTemplate.set($any($event.target).value)" data-test="template-select">
          @for (t of templates(); track t.id) { <option [value]="t.id" [selected]="t.id === card().templateId">{{ t.name }}</option> }
        </select>
        <button uiButton size="sm" type="button" [disabled]="busy() || !pendingTemplate() || pendingTemplate() === card().templateId" (click)="applyTemplate()" data-test="template-apply">
          {{ 'onboarding.plan.applyTemplate' | transloco }}
        </button>
      }
      @if (editable() && card().canEditPlan) {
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
                @if (t.status === 'open' && canComplete(t)) {
                  <button uiButton size="sm" type="button" (click)="dialog.set({ kind: 'complete', task: t })" data-test="task-complete">{{ 'onboarding.task.complete' | transloco }}</button>
                }
                @if (editable() && card().canEditPlan && (t.status === 'open' || t.status === 'pending_approval')) {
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
          <app-complete-dialog [taskId]="d.task.id" [title]="d.task.title" [category]="d.task.category" [documentRequired]="d.task.documentRequired" [workEmail]="card().workEmail"
                               (done)="finish('onboarding.task.completed')" (closed)="dialog.set(null)" />
        }
        @case ('document') {
          <app-document-dialog [taskId]="d.task.id" [title]="d.task.title" (done)="finish('onboarding.document.saved')" (closed)="dialog.set(null)" />
        }
        @case ('reject') {
          <app-reason-dialog [title]="'onboarding.task.rejectTitle' | transloco" [label]="'onboarding.task.rejectReason' | transloco"
                             [confirmLabel]="'onboarding.task.reject' | transloco" [danger]="true" (confirmed)="reject(d.task, $event)" (closed)="dialog.set(null)" />
        }
        @case ('skip') {
          <app-reason-dialog [title]="'onboarding.task.skipTitle' | transloco" [message]="'onboarding.task.skipText' | transloco: { title: d.task.title }"
                             [withText]="false" [confirmLabel]="'onboarding.task.skip' | transloco" (confirmed)="skip(d.task)" (closed)="dialog.set(null)" />
        }
        @case ('form') {
          @if (features.reference(); as ref) {
            <app-task-form-dialog [caseId]="card().id" [reference]="ref" [task]="d.task" (saved)="finish('onboarding.task.saved')" (closed)="dialog.set(null)" />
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
    select { min-height: 30px; border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 0 8px; font: 13px var(--ui-sans); background: var(--ui-bg); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CasePlan {
  readonly card = input.required<CaseCardDto>();
  readonly changed = output<void>();

  private readonly api = inject(OnboardingService);
  private readonly auth = inject(AuthService);
  private readonly files = inject(FilesService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly features = inject(OnboardingFeatures);
  protected readonly perms = PERMISSIONS;

  protected readonly grouping = signal<Grouping>('phase');
  protected readonly dialog = signal<Dialog | null>(null);
  protected readonly busy = signal(false);
  protected readonly templates = signal<TemplateDto[]>([]);
  protected readonly pendingTemplate = signal('');

  protected readonly editable = computed(() => ACTIVE_CASE.includes(this.card().status));
  protected readonly canApplyTemplate = computed(() => this.card().canManage && this.card().status === 'preboarding' && this.templates().length > 0);

  protected readonly groups = computed(() => {
    const tasks = this.card().tasks;
    const t = (k: string) => this.i18n.translate(k);
    if (this.grouping() === 'phase') {
      return ['preboarding', 'first_day', 'probation']
        .map((p) => ({ key: p, label: t(`onboarding.phase.${p}`), tasks: tasks.filter((x) => x.phase === p) }))
        .filter((g) => g.tasks.length > 0);
    }
    const key = (x: TaskDto) => (x.assigneeKind === 'role' ? `role:${x.assigneeRole}` : x.assigneeKind);
    const keys = [...new Set(tasks.map(key))];
    return keys.map((k) => ({
      key: k.replace(':', '-'),
      label: k.startsWith('role:') ? t(`onboarding.role.${k.slice(5)}`) : t(`onboarding.assigneeKind.${k}`),
      tasks: tasks.filter((x) => key(x) === k),
    }));
  });

  constructor() {
    // шаблони бачить лише той, хто має onboarding.template.read; перемикач потрібен лише кадровику
    const auth = this.auth;
    if (auth.hasPermission(PERMISSIONS.onboardingTemplateRead) && auth.hasPermission(PERMISSIONS.onboardingCaseWrite)) {
      this.api.listOnboardingTemplates({}).subscribe((l) => this.templates.set(l.filter((x) => x.active)));
    }
  }

  /**
   * На картці «Виконано» показуємо там, де закриває кадровик чи керівник; ІТ й АГВ — з «Моїх задач»,
   * наставник і новачок — зі своїх кабінетів. Остаточно вирішує бекенд.
   */
  protected canComplete(t: TaskDto): boolean {
    if (!this.auth.hasPermission(PERMISSIONS.onboardingTaskComplete)) return false;
    // Пункт керівника закриває сам керівник справи (кадровик теж має право погоджувати, але не виконує за керівника).
    if (t.assigneeKind === 'manager') return this.card().canEditPlan && !this.card().canManage;
    if (t.assigneeKind === 'role' && t.assigneeRole === 'hr_admin') return this.card().canManage;
    return false;
  }

  protected tone = (s: string) => TASK_STATUS_TONE[s] ?? 'neutral';
  protected isClosed = (t: TaskDto) => ['done', 'not_needed', 'cancelled'].includes(t.status);
  protected readonly n = num;

  protected executor(t: TaskDto): string {
    const base = t.assigneeKind === 'role' ? this.i18n.translate(`onboarding.role.${t.assigneeRole}`) : this.i18n.translate(`onboarding.assigneeKind.${t.assigneeKind}`);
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
  protected applyTemplate(): void {
    this.run(this.api.applyOnboardingTemplate({ id: this.card().id, body: { templateId: this.pendingTemplate() } }), 'onboarding.plan.templateApplied');
  }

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
}
