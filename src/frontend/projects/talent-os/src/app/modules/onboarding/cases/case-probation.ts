import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CaseCardDto, CheckpointDto, FeedbackDto, FormDto, OffboardingService, OnboardingService } from 'api';
import { forkJoin } from 'rxjs';
import { UiButton, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { CHECKPOINT_TONE, ONBOARDING_STYLES, num } from '../common';
import { DecisionDialog } from '../dialogs/decision-dialog';
import { FormDialog } from '../dialogs/form-dialog';
import { ReasonDialog } from '../dialogs/reason-dialog';
import { OffboardingFeatures } from '../offboarding/offboarding-features';
import { OnboardingFeatures } from '../onboarding-features';

type Decision = 'passed' | 'extended' | 'terminated_early';
interface FeedbackBlock { day: number; columns: string[]; rows: { text: string; cells: Record<string, string> }[]; }

/** Вкладка «Випробувальний термін» (екран 03): день N, контрольні точки, feedback поруч, рішення керівника, «наказ оформлено». */
@Component({
  selector: 'app-case-probation',
  imports: [TranslocoPipe, UiButton, UiIcon, UiStatusBadge, HasPermissionDirective, KyivDatePipe, DecisionDialog, FormDialog, ReasonDialog],
  template: `
    <div class="stats">
      <div class="card"><h3>{{ 'onboarding.probation.day' | transloco }}</h3>
        <div class="big" data-test="day">@if (card().dayNumber !== null) { {{ card().dayNumber }} / {{ card().probationDays }} } @else { — }</div></div>
      <div class="card"><h3>{{ 'onboarding.probation.plan' | transloco }}</h3>
        <div class="big">{{ card().tasksDone }} / {{ card().tasksTotal }}</div><span class="ui-mute small">{{ 'onboarding.probation.tasksDone' | transloco }}</span></div>
      <div class="card"><h3>{{ 'onboarding.probation.end' | transloco }}</h3>
        <div class="big ui-mono">{{ card().probationEndDate ? (card().probationEndDate | kyivDate) : '—' }}</div></div>
      <div class="card"><h3>{{ 'onboarding.probation.readiness' | transloco }}</h3>
        <div class="big" data-test="readiness">{{ readiness() !== null ? readiness() + ' / 5' : '—' }}</div>
        <span class="ui-mute small">{{ 'onboarding.probation.readinessNote' | transloco }}</span></div>
    </div>

    <section class="card" data-test="decision-card">
      <div class="row">
        <h2 class="grow">{{ 'onboarding.decision.title' | transloco }}</h2>
        @if (canDecide()) {
          <button *hasPermission="perms.onboardingProbationDecide" uiButton type="button" (click)="deciding.set('extended')" data-test="decide-extended">{{ 'onboarding.decision.extended' | transloco }}</button>
          <button *hasPermission="perms.onboardingProbationDecide" uiButton type="button" (click)="deciding.set('terminated_early')" data-test="decide-terminated">{{ 'onboarding.decision.terminated_early' | transloco }}</button>
          <button *hasPermission="perms.onboardingProbationDecide" uiButton variant="primary" type="button" (click)="deciding.set('passed')" data-test="decide-passed">
            <ui-icon name="check" [size]="14" /> {{ 'onboarding.decision.passed' | transloco }}</button>
        }
      </div>
      @if (card().decision; as d) {
        <p data-test="decision-result">
          <ui-status-badge [tone]="d.decision === 'terminated_early' ? 'bad' : d.decision === 'extended' ? 'warn' : 'ok'">{{ 'onboarding.decision.result.' + d.decision | transloco }}</ui-status-badge>
          <span class="ui-mono"> {{ d.decidedAt | kyivDate: true }}</span>
          @if (d.newEndDate) { · {{ 'onboarding.decision.newEndShort' | transloco }} <span class="ui-mono">{{ d.newEndDate | kyivDate }}</span> }
        </p>
        <div class="row">
          @if (d.acknowledged) {
            <ui-status-badge tone="ok" data-test="ack-done">{{ 'onboarding.decision.acked' | transloco }}</ui-status-badge>
            @if (d.decision === 'terminated_early' && card().canManage && offboardingOn()) {
              <button *hasPermission="perms.offboardingCaseManage" uiButton variant="primary" type="button" [disabled]="busy()" (click)="createExit()" data-test="create-exit">
                {{ 'onboarding.decision.createExit' | transloco }}</button>
            }
          } @else {
            <span class="ui-mute">{{ 'onboarding.decision.waitingAck' | transloco }}</span>
            @if (card().canManage) {
              <button uiButton type="button" [disabled]="busy()" (click)="resetting.set(true)" data-test="decision-reset">{{ 'onboarding.decision.reset' | transloco }}</button>
              <button *hasPermission="perms.onboardingProbationAck" uiButton variant="primary" type="button" [disabled]="busy()" (click)="ack()" data-test="ack">
                {{ 'onboarding.decision.ack' | transloco }}</button>
            }
          }
        </div>
      } @else {
        <p class="ui-mute">{{ 'onboarding.decision.none' | transloco }}</p>
      }
    </section>

    <section class="card">
      <h2>{{ 'onboarding.checkpoints.title' | transloco }}</h2>
      <div class="cps" data-test="checkpoints">
        @for (c of card().checkpoints; track c.id) {
          <article class="cp" [attr.data-status]="c.status" [attr.data-day]="c.day">
            <div class="row"><strong>{{ 'onboarding.checkpoints.day' | transloco: { day: c.day } }}</strong>
              <ui-status-badge [tone]="tone(c.status)">{{ 'onboarding.checkpointStatus.' + c.status | transloco }}</ui-status-badge></div>
            <div class="ui-mute">{{ c.title }}</div>
            <div class="ui-mono ui-mute small">{{ c.dueDate | kyivDate }}</div>
            @if (c.meetingWith) {
              <div class="small">
                {{ 'onboarding.checkpoints.meeting' | transloco: { who: ('onboarding.meetingWith.' + c.meetingWith | transloco) } }}
                @if (c.meetingHeldAt) { <ui-icon name="check" [size]="12" /> <span class="ui-mono">{{ c.meetingHeldAt | kyivDate }}</span> }
                @else if (c.status !== 'cancelled') { <button class="link" type="button" (click)="held(c)" data-test="meeting-held">{{ 'onboarding.checkpoints.markHeld' | transloco }}</button> }
              </div>
            }
            @for (f of c.forms; track f) {
              <div class="small form-line" [attr.data-form]="f">
                {{ 'onboarding.forms.' + f | transloco }}
                @if (isSubmitted(c, f)) { <ui-icon name="check" [size]="12" /> }
                @else if (canFill(f)) {
                  <button class="link" type="button" (click)="fill(c, f)" [attr.data-test]="'fill-' + f">{{ (isEmployeeForm(f) ? 'onboarding.checkpoints.fillPaper' : 'onboarding.checkpoints.fill') | transloco }}</button>
                }
              </div>
            }
          </article>
        } @empty { <p class="ui-mute">{{ 'onboarding.checkpoints.empty' | transloco }}</p> }
      </div>
    </section>

    @if (card().canSeeFeedback) {
      <section class="card" data-test="feedback">
        <div class="row">
          <h2 class="grow">{{ 'onboarding.feedback.title' | transloco }}</h2>
          <button uiButton size="sm" type="button" [disabled]="busy()" (click)="loadFeedback()" data-test="feedback-load">
            {{ (blocks() === null ? 'onboarding.feedback.show' : 'onboarding.feedback.refresh') | transloco }}</button>
        </div>
        <p class="ui-mute small">{{ 'onboarding.feedback.note' | transloco }}</p>
        @for (b of blocks() ?? []; track b.day) {
          <h3>{{ 'onboarding.feedback.forDay' | transloco: { day: b.day } }}</h3>
          <table>
            <thead><tr><th>{{ 'onboarding.feedback.question' | transloco }}</th>
              @for (col of b.columns; track col) { <th>{{ 'onboarding.respondent.' + col | transloco }}</th> }</tr></thead>
            <tbody>
              @for (r of b.rows; track r.text) {
                <tr><td>{{ r.text }}</td>@for (col of b.columns; track col) { <td class="ui-mono">{{ r.cells[col] ?? '—' }}</td> }</tr>
              }
            </tbody>
          </table>
        } @empty { @if (blocks() !== null) { <p class="ui-mute">{{ 'onboarding.feedback.empty' | transloco }}</p> } }
      </section>
    }

    @if (deciding(); as d) {
      <app-decision-dialog [caseId]="card().id" [decision]="d" [currentEnd]="card().probationEndDate" [startDate]="card().startDate"
                           [maxDays]="maxDays()" (decided)="decided()" (closed)="deciding.set(null)" />
    }
    @if (resetting()) {
      <app-reason-dialog [title]="'onboarding.decision.resetTitle' | transloco" [message]="'onboarding.decision.resetText' | transloco"
                         [withText]="false" [confirmLabel]="'onboarding.decision.reset' | transloco" [danger]="true"
                         (confirmed)="reset()" (closed)="resetting.set(false)" />
    }
    @if (filling(); as f) {
      <app-form-dialog [checkpointId]="f.checkpoint.id" [formCode]="f.code" [onPaper]="isEmployeeForm(f.code)" (submitted)="submitted()" (closed)="filling.set(null)" />
    }
  `,
  styles: `${ONBOARDING_STYLES}
    :host { display: flex; flex-direction: column; gap: 16px; }
    .stats { display: grid; grid-template-columns: repeat(4, 1fr); gap: 16px; }
    .big { font-size: 22px; font-weight: 600; letter-spacing: -0.01em; }
    .small { font-size: 12px; }
    .cps { display: grid; grid-template-columns: repeat(5, 1fr); gap: 10px; }
    .cp { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 10px 12px; display: flex; flex-direction: column; gap: 4px; }
    .cp[data-status='due'] { border-color: var(--ui-acc); }
    .cp[data-status='missed'] { border-color: var(--ui-bad); }
    .link { border: 0; background: none; color: var(--ui-acc); cursor: pointer; padding: 0; font: 12px var(--ui-sans); }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { text-align: left; padding: 7px 8px; border-bottom: 1px solid var(--ui-line); }
    th { color: var(--ui-mute); font-weight: 500; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CaseProbation {
  readonly card = input.required<CaseCardDto>();
  readonly changed = output<void>();

  private readonly api = inject(OnboardingService);
  private readonly exit = inject(OffboardingService);
  private readonly router = inject(Router);
  private readonly offboarding = inject(OffboardingFeatures);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly features = inject(OnboardingFeatures);
  protected readonly perms = PERMISSIONS;
  protected readonly busy = signal(false);
  protected readonly deciding = signal<Decision | null>(null);
  protected readonly resetting = signal(false);
  protected readonly filling = signal<{ checkpoint: CheckpointDto; code: string } | null>(null);
  protected readonly blocks = signal<FeedbackBlock[] | null>(null);
  protected readonly feedback = signal<FeedbackDto | null>(null);

  protected readonly maxDays = computed(() => num(this.features.reference()?.probationMaxDays ?? 180));
  protected readonly canDecide = computed(() => {
    const c = this.card();
    if (c.decision?.acknowledged) return false;
    return ['probation', 'extended'].includes(c.status) || (['completed', 'terminated'].includes(c.status) && !!c.decision);
  });
  /** Готовність — з рішення (його бачать керівник і HR із правом на feedback). */
  protected readonly readiness = computed(() => {
    const d = this.feedback()?.decisions.filter((x) => !x.revokedAt).at(-1);
    return d?.readiness != null ? num(d.readiness) : null;
  });

  protected tone = (s: string) => CHECKPOINT_TONE[s] ?? 'neutral';
  protected isSubmitted = (c: CheckpointDto, f: string) => c.submittedForms.includes(f);
  protected isEmployeeForm = (f: string) => f.startsWith('employee');

  /** Керівник заповнює свої анкети; кадровик — паперову анкету працівника (лише в паперовому режимі). */
  protected canFill(code: string): boolean {
    const c = this.card();
    if (c.status === 'cancelled') return false;
    if (code.startsWith('manager')) return this.hasManagerRole();
    if (code.startsWith('employee')) return c.paperMode && c.canManage && this.hasHrRole();
    return false;
  }
  private readonly auth = inject(AuthService);
  private hasManagerRole(): boolean { return this.auth.hasPermission(PERMISSIONS.onboardingProbationDecide); }
  private hasHrRole(): boolean { return this.auth.hasPermission(PERMISSIONS.onboardingProbationAck); }

  protected held(c: CheckpointDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.markOnboardingMeeting({ id: c.id, body: { heldAt: new Date().toISOString(), comment: null } }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('onboarding.checkpoints.heldDone')); this.changed.emit(); },
      error: () => this.busy.set(false),
    });
  }

  protected fill(c: CheckpointDto, code: string): void { this.filling.set({ checkpoint: c, code }); }
  protected submitted(): void { this.filling.set(null); this.toast.success(this.i18n.translate('onboarding.form.done')); this.changed.emit(); if (this.blocks() !== null) this.loadFeedback(); }
  protected decided(): void { this.deciding.set(null); this.toast.success(this.i18n.translate('onboarding.decision.done')); this.changed.emit(); }

  protected readonly offboardingOn = this.offboarding.moduleOn;

  /** Справа звільнення з дострокового завершення ВТ: заповнена даними справи адаптації (категорія «не пройшов ВТ»). */
  protected createExit(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.exit.createExitCaseFromOnboarding({ onboardingCaseId: this.card().id }).subscribe({
      next: (c) => { this.busy.set(false); this.toast.success(this.i18n.translate('onboarding.decision.createExitDone')); void this.router.navigate(['/offboarding', c.id]); },
      error: () => this.busy.set(false),
    });
  }

  protected ack(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.acknowledgeOnboardingDecision({ id: this.card().id, body: { fileId: null } }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('onboarding.decision.ackDone')); this.changed.emit(); },
      error: () => this.busy.set(false),
    });
  }

  /** Кадровик скидає непідтверджене рішення: статус, кінець ВТ, пункти плану й підсумкова точка повертаються як були. */
  protected reset(): void {
    this.resetting.set(false);
    if (this.busy()) return;
    this.busy.set(true);
    this.api.resetOnboardingDecision({ id: this.card().id }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('onboarding.decision.resetDone')); this.changed.emit(); },
      error: () => this.busy.set(false),
    });
  }

  /** Відповіді анкет (перегляд пише запис у журнал доступу): питання зліва, керівник і працівник поруч. */
  protected loadFeedback(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.getOnboardingFeedback({ id: this.card().id }).subscribe({
      next: (fb) => {
        this.feedback.set(fb);
        const codes = [...new Set(fb.responses.map((r) => r.formCode))];
        if (codes.length === 0) { this.blocks.set([]); this.busy.set(false); return; }
        forkJoin(codes.map((c) => this.api.getOnboardingForm({ code: c }))).subscribe({
          next: (forms) => { this.blocks.set(buildBlocks(fb, forms, (k) => this.i18n.translate(k))); this.busy.set(false); },
          error: () => this.busy.set(false),
        });
      },
      error: () => this.busy.set(false),
    });
  }
}

/** Таблиці «питання × респондент» за днями контрольних точок. */
export function buildBlocks(fb: FeedbackDto, forms: FormDto[], t: (key: string) => string): FeedbackBlock[] {
  const byCode = new Map(forms.map((f) => [f.code, f]));
  const days = [...new Set(fb.responses.map((r) => num(r.day)))].sort((a, b) => a - b);
  return days.map((day) => {
    const rs = fb.responses.filter((r) => num(r.day) === day);
    const columns = [...new Set(rs.map((r) => r.respondent))];
    const rowMap = new Map<string, { text: string; cells: Record<string, string> }>();
    for (const r of rs) {
      const form = byCode.get(r.formCode);
      const answers = (r.answers ?? {}) as Record<string, unknown>;
      for (const q of form?.questions ?? []) {
        const v = answers[q.key];
        if (v === undefined) continue;
        const row = rowMap.get(q.text) ?? { text: q.text, cells: {} };
        row.cells[r.respondent] = q.type === 'scale5' ? `${v}/5` : q.type === 'yes_no' ? (v ? t('app.yes') : t('app.no')) : String(v);
        rowMap.set(q.text, row);
      }
      if (r.onPaper) {
        const row = rowMap.get('·paper') ?? { text: t('onboarding.feedback.paperMark'), cells: {} };
        row.cells[r.respondent] = t('app.yes');
        rowMap.set('·paper', row);
      }
    }
    return { day, columns, rows: [...rowMap.values()] };
  });
}
