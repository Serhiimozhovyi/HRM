import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AdminTaskDto, AgentClientDto, AiTasksService, LegalGateDto, ToolCallDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDialog, UiFormField, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { AI_TYPES } from '../../core/ai/ai-availability.service';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';

type Tab = 'agents' | 'tasks' | 'calls';
const STATUS_TONE: Record<string, 'neutral' | 'ai' | 'ok' | 'bad' | 'warn'> = {
  queued: 'neutral', claimed: 'ai', completed: 'ok', failed: 'bad', expired: 'warn', cancelled: 'neutral',
};
const OUTCOME_TONE: Record<string, 'ok' | 'warn' | 'bad'> = { ok: 'ok', denied: 'bad', invalid: 'warn', error: 'bad' };

/**
 * Адмінка «AI-агенти» (`ai.agent-client.manage`): зареєстровані агенти й їхні токени (показ один раз, відкликання),
 * черга задач без змісту, журнал викликів агента і стан юридичного замка (лише перегляд: замок — конфігурація середовища).
 */
@Component({
  selector: 'app-ai-agents',
  imports: [
    ReactiveFormsModule, TranslocoPipe, KyivDatePipe, UiPageHeader, UiDataTable, UiCell, UiButton, UiDialog, UiFormField, UiIcon, UiStatusBadge,
  ],
  template: `
    <ui-page-header [title]="'aiAdmin.title' | transloco" [subtitle]="'aiAdmin.subtitle' | transloco" />

    @if (gate(); as g) {
      <section class="gate" data-test="legal-gate" [class.closed]="g.required && !g.open">
        <strong>{{ 'aiAdmin.gate.title' | transloco }}:</strong>
        @if (!g.required) { <span data-test="gate-state">{{ 'aiAdmin.gate.notRequired' | transloco }}</span> }
        @else if (g.open) { <span data-test="gate-state">{{ 'aiAdmin.gate.approved' | transloco: { ref: g.approvalRef, date: g.approvedOn | kyivDate } }}</span> }
        @else { <span data-test="gate-state">{{ 'aiAdmin.gate.notApproved' | transloco }}</span> }
        <span class="ui-mute">{{ 'aiAdmin.gate.types' | transloco }}: {{ gateTypes() }}</span>
      </section>
    }

    <div class="tabs" role="tablist">
      <button role="tab" type="button" [attr.aria-selected]="tab() === 'agents'" (click)="tab.set('agents')" data-test="tab-agents">{{ 'aiAdmin.tabs.agents' | transloco }}</button>
      @if (canTasks) { <button role="tab" type="button" [attr.aria-selected]="tab() === 'tasks'" (click)="openTasks()" data-test="tab-tasks">{{ 'aiAdmin.tabs.tasks' | transloco }}</button> }
      @if (canCalls) { <button role="tab" type="button" [attr.aria-selected]="tab() === 'calls'" (click)="openCalls()" data-test="tab-calls">{{ 'aiAdmin.tabs.calls' | transloco }}</button> }
    </div>

    @switch (tab()) {
      @case ('agents') {
        <section class="card">
          <h2>{{ 'aiAdmin.create.title' | transloco }}</h2>
          <form [formGroup]="form" (ngSubmit)="create()" novalidate>
            <ui-form-field #n [label]="'aiAdmin.create.name' | transloco" [required]="true">
              <input [id]="n.controlId" formControlName="name" data-test="agent-name" />
            </ui-form-field>
            <fieldset>
              <legend>{{ 'aiAdmin.create.types' | transloco }}</legend>
              @for (t of types; track t) {
                <label><input type="checkbox" [checked]="chosenTypes().has(t)" (change)="toggleType(t)" [attr.data-test]="'type-' + t" /> <span class="ui-mono">{{ t }}</span></label>
              }
            </fieldset>
            <ui-form-field #d [label]="'aiAdmin.create.days' | transloco" [hint]="'aiAdmin.create.daysHint' | transloco">
              <input [id]="d.controlId" formControlName="days" type="number" min="1" max="90" data-test="agent-days" />
            </ui-form-field>
            <button uiButton variant="primary" type="submit" [disabled]="form.invalid || chosenTypes().size === 0 || busy()" data-test="agent-create">
              {{ 'aiAdmin.create.submit' | transloco }}
            </button>
          </form>
        </section>
        <ui-data-table [caption]="'aiAdmin.tabs.agents' | transloco" [columns]="agentColumns" [rows]="agents()" [loading]="loading()"
                       [emptyTitle]="'aiAdmin.agents.empty' | transloco" [loadingLabel]="'app.loading' | transloco">
          <ng-template uiCell="allowedTypes" let-row><span class="ui-mono">{{ $any(row).allowedTypes.join(', ') }}</span></ng-template>
          <ng-template uiCell="expiresAt" let-row>{{ $any(row).expiresAt | kyivDate }}</ng-template>
          <ng-template uiCell="lastUsedAt" let-row>{{ $any(row).lastUsedAt ? ($any(row).lastUsedAt | kyivDate: true) : '—' }}</ng-template>
          <ng-template uiCell="status" let-row>
            @if ($any(row).revokedAt) { <ui-status-badge tone="bad">{{ 'aiAdmin.agents.revoked' | transloco }}</ui-status-badge> }
            @else { <ui-status-badge tone="ok">{{ 'aiAdmin.agents.active' | transloco }}</ui-status-badge> }
          </ng-template>
          <ng-template uiCell="actions" let-row>
            @if (!$any(row).revokedAt) {
              <button uiButton size="sm" variant="danger" type="button" (click)="revoking.set($any(row))" data-test="agent-revoke">{{ 'aiAdmin.agents.revoke' | transloco }}</button>
            }
          </ng-template>
        </ui-data-table>
      }
      @case ('tasks') {
        <div class="row">
          <button uiButton type="button" (click)="loadTasks()" data-test="tasks-refresh"><ui-icon name="refresh" [size]="14" /> {{ 'aiAdmin.refresh' | transloco }}</button>
        </div>
        <ui-data-table [caption]="'aiAdmin.tabs.tasks' | transloco" [columns]="taskColumns" [rows]="tasks()" [loading]="loading()"
                       [emptyTitle]="'aiAdmin.tasks.empty' | transloco" [loadingLabel]="'app.loading' | transloco">
          <ng-template uiCell="status" let-row><ui-status-badge [tone]="statusTone($any(row).status)">{{ 'ai.status.' + $any(row).status | transloco }}</ui-status-badge></ng-template>
          <ng-template uiCell="attempts" let-row>{{ $any(row).attempts }} / {{ $any(row).maxAttempts }}</ng-template>
          <ng-template uiCell="createdAt" let-row>{{ $any(row).createdAt | kyivDate: true }}</ng-template>
          <ng-template uiCell="finishedAt" let-row>{{ $any(row).finishedAt ? ($any(row).finishedAt | kyivDate: true) : '—' }}</ng-template>
          <ng-template uiCell="errorCode" let-row>{{ $any(row).errorCode ?? '—' }}</ng-template>
        </ui-data-table>
      }
      @case ('calls') {
        <div class="row">
          <button uiButton type="button" (click)="loadCalls()" data-test="calls-refresh"><ui-icon name="refresh" [size]="14" /> {{ 'aiAdmin.refresh' | transloco }}</button>
        </div>
        <ui-data-table [caption]="'aiAdmin.tabs.calls' | transloco" [columns]="callColumns" [rows]="calls()" [loading]="loading()"
                       [emptyTitle]="'aiAdmin.calls.empty' | transloco" [loadingLabel]="'app.loading' | transloco">
          <ng-template uiCell="at" let-row>{{ $any(row).at | kyivDate: true }}</ng-template>
          <ng-template uiCell="outcome" let-row><ui-status-badge [tone]="outcomeTone($any(row).outcome)">{{ $any(row).outcome }}</ui-status-badge></ng-template>
          <ng-template uiCell="durationMs" let-row>{{ $any(row).durationMs }} {{ 'aiAdmin.ms' | transloco }}</ng-template>
        </ui-data-table>
      }
    }

    @if (created(); as c) {
      <ui-dialog [title]="'aiAdmin.token.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="created.set(null)">
        <p class="warn">{{ 'aiAdmin.token.once' | transloco }}</p>
        <code class="token ui-mono" data-test="agent-token">{{ c.token }}</code>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="copy(c.token)" data-test="token-copy"><ui-icon name="copy" [size]="14" /> {{ 'publications.copy' | transloco }}</button>
          <button uiButton variant="primary" type="button" (click)="created.set(null)" data-test="token-close">{{ 'aiAdmin.token.done' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
    @if (revoking(); as r) {
      <ui-dialog [title]="'aiAdmin.revoke.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="revoking.set(null)">
        <p>{{ 'aiAdmin.revoke.text' | transloco: { name: r.name } }}</p>
        <ng-container uiDialogActions>
          <button uiButton variant="ghost" type="button" (click)="revoking.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="danger" type="button" (click)="revoke(r)" data-test="revoke-confirm">{{ 'aiAdmin.agents.revoke' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: `
    .gate { display: flex; gap: 10px; flex-wrap: wrap; align-items: baseline; font-size: 13px; background: var(--ui-ai-2); border: 1px solid var(--ui-ai-3); border-radius: var(--ui-r); padding: 10px 14px; margin-bottom: 14px; }
    .gate.closed { background: var(--ui-warn-2); border-color: var(--ui-warn); }
    .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--ui-line); margin-bottom: 14px; }
    .tabs button { border: 0; background: none; padding: 8px 12px; cursor: pointer; font: 500 13px var(--ui-sans); color: var(--ui-mute); border-bottom: 2px solid transparent; }
    .tabs button[aria-selected='true'] { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; margin-bottom: 14px; }
    h2 { font-size: 14px; font-weight: 600; margin-bottom: 10px; }
    form { display: flex; flex-direction: column; gap: 10px; max-width: 520px; align-items: flex-start; }
    form ui-form-field { align-self: stretch; } fieldset { border: 0; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 4px; font-size: 13px; }
    legend { font-size: 12px; color: var(--ui-mute); margin-bottom: 4px; }
    .row { margin-bottom: 10px; } .warn { color: var(--ui-warn); margin: 0; }
    .token { display: block; padding: 10px 12px; background: var(--ui-bg-2); border-radius: var(--ui-r); overflow-wrap: anywhere; user-select: all; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AiAgents implements OnInit {
  private readonly api = inject(AiTasksService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly auth = inject(AuthService);

  protected readonly types = Object.values(AI_TYPES);
  protected readonly canTasks = this.auth.hasPermission(PERMISSIONS.aiTaskRead);
  protected readonly canCalls = this.auth.hasPermission(PERMISSIONS.aiToolLogRead);
  protected readonly tab = signal<Tab>('agents');
  protected readonly loading = signal(true);
  protected readonly busy = signal(false);
  protected readonly agents = signal<AgentClientDto[]>([]);
  protected readonly tasks = signal<AdminTaskDto[]>([]);
  protected readonly calls = signal<ToolCallDto[]>([]);
  protected readonly gate = signal<LegalGateDto | null>(null);
  protected readonly created = signal<{ token: string } | null>(null);
  protected readonly revoking = signal<AgentClientDto | null>(null);
  protected readonly chosenTypes = signal<Set<string>>(new Set());
  protected readonly gateTypes = computed(() => this.gate()?.types.map((t) => t.type).join(', ') ?? '');

  protected readonly form = new FormGroup({
    name: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(100)] }),
    days: new FormControl(90, { nonNullable: true, validators: [Validators.min(1), Validators.max(90)] }),
  });

  private cols(prefix: string, keys: string[], mono: string[] = []): UiColumn[] {
    return keys.map((k) => ({ key: k, header: this.i18n.translate(`aiAdmin.${prefix}.columns.${k}`), mono: mono.includes(k) }));
  }
  protected readonly agentColumns = this.cols('agents', ['name', 'tokenPrefix', 'allowedTypes', 'expiresAt', 'lastUsedAt', 'status', 'actions'], ['tokenPrefix']);
  protected readonly taskColumns = this.cols('tasks', ['type', 'status', 'subjectType', 'attempts', 'createdAt', 'finishedAt', 'errorCode'], ['type']);
  protected readonly callColumns = this.cols('calls', ['at', 'endpoint', 'outcome', 'clientId', 'taskId', 'durationMs', 'ip'], ['endpoint', 'clientId', 'taskId', 'ip']);

  ngOnInit(): void {
    this.loadAgents();
    // стан замка — лише перегляд; потрібен дозвіл на тогли (його має hr_admin), без нього блок не показуємо
    if (this.auth.hasPermission(PERMISSIONS.togglesRead)) this.api.getAiLegalGate().subscribe({ next: (g) => this.gate.set(g), error: () => undefined });
  }

  protected statusTone(s: string) { return STATUS_TONE[s] ?? 'neutral'; }
  protected outcomeTone(o: string) { return OUTCOME_TONE[o] ?? 'neutral'; }

  private loadAgents(): void {
    this.loading.set(true);
    this.api.listAgentClients().subscribe({ next: (l) => { this.agents.set(l); this.loading.set(false); }, error: () => this.loading.set(false) });
  }

  protected openTasks(): void { this.tab.set('tasks'); this.loadTasks(); }
  protected openCalls(): void { this.tab.set('calls'); this.loadCalls(); }

  protected loadTasks(): void {
    this.loading.set(true);
    this.api.listAiAdminTasks({ limit: 100 }).subscribe({ next: (l) => { this.tasks.set(l); this.loading.set(false); }, error: () => this.loading.set(false) });
  }

  protected loadCalls(): void {
    this.loading.set(true);
    this.api.listAiToolCalls({ limit: 100 }).subscribe({ next: (l) => { this.calls.set(l); this.loading.set(false); }, error: () => this.loading.set(false) });
  }

  protected toggleType(t: string): void {
    this.chosenTypes.update((s) => { const n = new Set(s); if (!n.delete(t)) n.add(t); return n; });
  }

  protected create(): void {
    if (this.form.invalid || this.busy() || this.chosenTypes().size === 0) return;
    this.busy.set(true);
    const v = this.form.getRawValue();
    this.api.createAgentClient({
      body: { name: v.name.trim(), allowedTypes: [...this.chosenTypes()], expiresInDays: v.days, webhookUrl: null, webhookSecret: null },
    }).subscribe({
      next: (c) => {
        this.busy.set(false);
        // токен показується один раз: лише в діалозі, у список потрапляє тільки префікс
        this.created.set({ token: c.token });
        this.agents.update((l) => [c.client, ...l]);
        this.form.reset({ name: '', days: 90 });
        this.chosenTypes.set(new Set());
      },
      error: () => this.busy.set(false),
    });
  }

  protected revoke(c: AgentClientDto): void {
    this.api.revokeAgentClient({ id: c.id }).subscribe(() => {
      this.revoking.set(null);
      this.toast.success(this.i18n.translate('aiAdmin.agents.revokedDone'));
      this.loadAgents();
    });
  }

  protected copy(token: string): void {
    navigator.clipboard.writeText(token).then(
      () => this.toast.success(this.i18n.translate('publications.copied')),
      () => this.toast.error(this.i18n.translate('publications.copyFailed')),
    );
  }
}
