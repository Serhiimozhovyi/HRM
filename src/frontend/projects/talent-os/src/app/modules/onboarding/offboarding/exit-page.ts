import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ExitCardDto, OffboardingService } from 'api';
import { UiButton, UiEmptyState, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { Observable } from 'rxjs';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { ONBOARDING_STYLES, initials, num } from '../common';
import { ReasonDialog } from '../dialogs/reason-dialog';
import { ExitAckDialog } from './dialogs/exit-ack-dialog';
import { ExitConfirmDialog } from './dialogs/exit-confirm-dialog';
import { ExitEditDialog } from './dialogs/exit-edit-dialog';
import { ExitReasonDialog } from './dialogs/exit-reason-dialog';
import { ExitHistory } from './exit-history';
import { ExitInterviewPanel } from './exit-interview-panel';
import { ExitPlan } from './exit-plan';
import { EXIT_ACTIVE, EXIT_STATUS_TONE } from './offboarding-common';
import { OffboardingFeatures } from './offboarding-features';
import { ListMemory } from '../../../core/list-state';

type Tab = 'plan' | 'history';
type Dialog = 'edit' | 'confirm' | 'reason' | 'cancel' | 'close' | 'order' | 'settlement' | 'archive';

/**
 * «Справа звільнення»: шапка, п'ять кроків процесу, деталі зі звіркою з 1С, одноступеневі дії (підтвердження керівника, наказ, розрахунок),
 * причина й повторний найм (код причини лише з `offboarding.reason.read`), exit interview, обхідний лист й історія.
 */
@Component({
  selector: 'app-exit-page',
  imports: [
    RouterLink, TranslocoPipe, UiButton, UiEmptyState, UiIcon, UiStatusBadge, KyivDatePipe, ReasonDialog,
    ExitEditDialog, ExitAckDialog, ExitConfirmDialog, ExitReasonDialog, ExitPlan, ExitHistory, ExitInterviewPanel,
  ],
  template: `
    @if (notFound()) {
      <ui-empty-state icon="info" [title]="'offboarding.case.notFound' | transloco" [description]="'offboarding.case.notFoundText' | transloco">
        <a uiButton routerLink="/offboarding" [queryParams]="back.params('offboarding')">{{ 'offboarding.list.title' | transloco }}</a>
      </ui-empty-state>
    } @else if (card(); as c) {
      <header class="head">
        <span class="avatar" aria-hidden="true">{{ initials(c.leaverName) }}</span>
        <div class="grow">
          <div class="crumbs"><a routerLink="/offboarding" [queryParams]="back.params('offboarding')">{{ 'offboarding.list.title' | transloco }}</a> / {{ c.leaverName }}</div>
          <h1 data-test="case-title">{{ 'offboarding.case.title' | transloco: { name: c.leaverName } }}</h1>
          <p class="sub">{{ c.positionName }} · {{ c.departmentName }} · {{ 'offboarding.case.lastDayShort' | transloco }} <span class="ui-mono">{{ c.lastDay | kyivDate }}</span></p>
        </div>
        <ui-status-badge [tone]="statusTone()" data-test="case-status">{{ 'offboarding.status.' + c.status | transloco }}</ui-status-badge>
        <span class="chip step" data-test="plan-chip">{{ 'offboarding.case.clearance' | transloco: { done: c.tasksDone, total: c.tasksTotal } }}</span>
        @if (active() && c.canManage) {
          <button uiButton type="button" (click)="dialog.set('edit')" data-test="case-edit">{{ 'offboarding.case.edit' | transloco }}</button>
        }
        @if (c.status === 'in_progress' && c.canManage) {
          <button uiButton variant="danger" type="button" (click)="dialog.set('cancel')" data-test="case-cancel">{{ 'offboarding.case.cancel' | transloco }}</button>
        }
        @if (c.status === 'separated' && c.canManage) {
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="dialog.set('close')" data-test="case-close">{{ 'offboarding.case.close' | transloco }}</button>
        }
      </header>

      @if (c.managerMissing && active()) {
        <p class="notice warn" data-test="manager-missing"><ui-icon name="alert" [size]="14" /> {{ (c.canManage ? 'offboarding.case.managerMissingHr' : 'offboarding.case.managerMissing') | transloco }}</p>
      }
      @if (c.orgDateDiffers && active()) {
        <p class="notice warn" data-test="org-differs"><ui-icon name="alert" [size]="14" />
          {{ 'offboarding.case.orgDiffers' | transloco: { orgDate: (c.orgEndDate | kyivDate), lastDay: (c.lastDay | kyivDate) } }}</p>
      }
      @if (c.status === 'cancelled') {
        <p class="notice" data-test="cancelled-note"><ui-icon name="info" [size]="14" /> {{ 'offboarding.case.cancelledNote' | transloco }}</p>
      }

      <div class="steps" data-test="steps">
        @for (s of c.steps; track s.number) {
          <div class="step-card" [attr.data-status]="s.status">
            <span [class]="'ico ' + s.status" aria-hidden="true"><ui-icon [name]="stepIcon(s.status)" [size]="14" /></span>
            <div>
              <strong>{{ s.number }}. {{ 'offboarding.steps.' + s.number | transloco }}</strong>
              <div class="ui-mute">{{ 'onboarding.stepStatus.' + s.status | transloco }}</div>
            </div>
          </div>
        }
      </div>

      <div class="grid2 top">
        <section class="card">
          <h2>{{ 'offboarding.case.details' | transloco }}</h2>
          <dl data-test="details">
            <dt>{{ 'offboarding.case.lastDay' | transloco }}</dt><dd class="ui-mono">{{ c.lastDay | kyivDate }}</dd>
            <dt>{{ 'offboarding.case.noticeDate' | transloco }}</dt><dd class="ui-mono">{{ c.noticeDate ? (c.noticeDate | kyivDate) : '—' }}</dd>
            <dt>{{ 'offboarding.case.manager' | transloco }}</dt><dd>{{ c.managerName || ('offboarding.case.noManager' | transloco) }}</dd>
            <dt>{{ 'offboarding.case.source' | transloco }}</dt>
            <dd>{{ 'offboarding.source.' + c.source | transloco }}
              @if (c.onboardingCaseId) { · <a [routerLink]="['/onboarding', c.onboardingCaseId]" data-test="to-onboarding">{{ 'offboarding.case.toOnboarding' | transloco }}</a> }
            </dd>
            <dt>{{ 'offboarding.case.orgEnd' | transloco }}</dt>
            <dd data-test="org-end">
              @if (c.orgEndDate) { <span class="ui-mono">{{ c.orgEndDate | kyivDate }}</span> } @else { <span class="ui-mute">{{ 'offboarding.case.orgEndNone' | transloco }}</span> }
              @if (c.orgDateDiffers) { <ui-status-badge tone="warn">{{ 'offboarding.case.differs' | transloco }}</ui-status-badge> }
            </dd>
            <dt>{{ 'offboarding.case.account' | transloco }}</dt>
            <dd>@if (c.accountDeactivatedAt) { <ui-status-badge tone="neutral" data-test="account-off">{{ 'offboarding.case.accountOff' | transloco: { date: (c.accountDeactivatedAt | kyivDate) } }}</ui-status-badge> }
              @else { <span class="ui-mute">{{ 'offboarding.case.accountOn' | transloco }}</span> }
              @if (!c.leaverUserId) { <ui-status-badge tone="warn" data-test="account-missing">{{ 'offboarding.case.accountMissing' | transloco }}</ui-status-badge> }
              @if (c.accountIssue) { <ui-status-badge tone="warn" data-test="account-issue">{{ 'offboarding.case.accountIssue' | transloco }}</ui-status-badge> }</dd>
          </dl>
        </section>

        <section class="card" data-test="actions-card">
          <h2>{{ 'offboarding.actions.title' | transloco }}</h2>
          <div class="act" data-test="act-confirm">
            <div class="grow">
              <strong>{{ 'offboarding.actions.confirm' | transloco }}</strong>
              <div class="ui-mute">@if (c.managerConfirmedAt) { {{ 'offboarding.actions.confirmedAt' | transloco }} <span class="ui-mono">{{ c.managerConfirmedAt | kyivDate }}</span> } @else { {{ 'offboarding.actions.confirmWait' | transloco }} }</div>
            </div>
            @if (active() && c.canApprove && (!c.orderAckAt || !c.managerConfirmedAt)) {
              <button uiButton size="sm" [variant]="c.managerConfirmedAt ? 'secondary' : 'primary'" type="button" (click)="dialog.set('confirm')" data-test="confirm-open">
                {{ (c.managerConfirmedAt ? 'offboarding.actions.confirmChange' : 'offboarding.actions.confirmDo') | transloco }}</button>
            }
          </div>
          <div class="act" data-test="act-order">
            <div class="grow">
              <strong>{{ 'offboarding.actions.order' | transloco }}</strong>
              <div class="ui-mute">@if (c.orderAckAt) { {{ 'offboarding.actions.doneAt' | transloco }} <span class="ui-mono">{{ c.orderAckAt | kyivDate }}</span> } @else if (!c.reasonCategory) { {{ 'offboarding.actions.orderNeedsReason' | transloco }} } @else { {{ 'offboarding.actions.orderWait' | transloco }} }</div>
            </div>
            @if (active() && c.canManage && !c.orderAckAt) {
              <button uiButton size="sm" variant="primary" type="button" [disabled]="busy() || !c.reasonCategory" (click)="dialog.set('order')" data-test="order-ack">{{ 'offboarding.actions.orderDo' | transloco }}</button>
            }
          </div>
          <div class="act" data-test="act-settlement">
            <div class="grow">
              <strong>{{ 'offboarding.actions.settlement' | transloco }}</strong>
              <div class="ui-mute">@if (c.settlementAckAt) { {{ 'offboarding.actions.doneAt' | transloco }} <span class="ui-mono">{{ c.settlementAckAt | kyivDate }}</span>@if (c.settlementAckByName) {, {{ c.settlementAckByName }}}
                @if (c.settledOn) { · {{ 'offboarding.actions.settledOnShort' | transloco }} <span class="ui-mono">{{ c.settledOn | kyivDate }}</span> }
                @if (c.settlementRef) { · {{ 'offboarding.actions.settlementRef' | transloco }} {{ c.settlementRef }} }
                <div>{{ 'offboarding.actions.settlementManual' | transloco }}</div> } @else { {{ 'offboarding.actions.settlementWait' | transloco }} }</div>
            </div>
            @if (active() && c.canManage && !c.settlementAckAt) {
              <button uiButton size="sm" variant="primary" type="button" [disabled]="busy()" (click)="dialog.set('settlement')" data-test="settlement-ack">{{ 'offboarding.actions.settlementDo' | transloco }}</button>
            }
          </div>
          <div class="act" data-test="act-archive">
            <div class="grow">
              <strong>{{ 'offboarding.actions.archive' | transloco }}</strong>
              <div class="ui-mute">@if (c.archiveAckAt) { {{ 'offboarding.actions.doneAt' | transloco }} <span class="ui-mono">{{ c.archiveAckAt | kyivDate }}</span>@if (c.archiveAckByName) {, {{ c.archiveAckByName }}}
                @if (c.archiveRef) { · {{ c.archiveRef }} } }
                @else if (!canArchive()) { {{ 'offboarding.actions.archiveWait' | transloco }} }
                @else if (n(c.documentsMissing) > 0) { {{ 'offboarding.actions.archiveMissing' | transloco: { n: n(c.documentsMissing) } }} }
                @else { {{ 'offboarding.actions.archiveReady' | transloco }} }</div>
            </div>
            @if (canArchive() && c.canManage && !c.archiveAckAt) {
              <button uiButton size="sm" variant="primary" type="button" [disabled]="n(c.documentsMissing) > 0" (click)="dialog.set('archive')" data-test="archive-ack">{{ 'offboarding.actions.archiveDo' | transloco }}</button>
            }
          </div>
          @if (c.status === 'separated' && c.canManage && c.tasksDone !== c.tasksTotal) {
            <p class="notice warn" data-test="close-hint"><ui-icon name="info" [size]="14" /> {{ 'offboarding.actions.closeHint' | transloco: { open: n(c.tasksTotal) - n(c.tasksDone) } }}</p>
          }
        </section>
      </div>

      <div class="grid2 top">
        <section class="card" data-test="reason-card">
          <div class="row"><h2 class="grow">{{ 'offboarding.reason.title' | transloco }}</h2>
            @if (active() && c.canManage && c.canReadReason) {
              <button uiButton size="sm" type="button" (click)="dialog.set('reason')" data-test="reason-edit">{{ 'offboarding.reason.edit' | transloco }}</button>
            }
          </div>
          <dl data-test="reason">
            <dt>{{ 'offboarding.reason.category' | transloco }}</dt>
            <dd>@if (c.reasonCategory) { {{ 'offboarding.categories.' + c.reasonCategory | transloco }} } @else { <span class="ui-mute">{{ 'offboarding.reason.notSet' | transloco }}</span> }</dd>
            @if (c.canReadReason) {
              <dt>{{ 'offboarding.reason.code' | transloco }}</dt><dd data-test="reason-code-view">{{ reasonTitle(c.reasonCode) }}</dd>
              <dt>{{ 'offboarding.reason.legalBasis' | transloco }}</dt><dd>{{ basisTitle(c.legalBasis) }}</dd>
              <dt>{{ 'offboarding.reason.comment' | transloco }}</dt><dd class="pre">{{ c.reasonComment || '—' }}</dd>
            }
            <dt>{{ 'offboarding.reason.rehire' | transloco }}</dt>
            <dd data-test="rehire-view">
              @if (c.rehire) {
                <ui-status-badge [tone]="c.rehire === 'yes' ? 'ok' : 'warn'">{{ 'offboarding.rehire.' + c.rehire | transloco }}</ui-status-badge>
                @if (c.rehireComment) { <div class="pre ui-mute">{{ c.rehireComment }}</div> }
              } @else { <span class="ui-mute">{{ (c.managerConfirmedAt ? 'offboarding.reason.rehireHidden' : 'offboarding.reason.rehireWait') | transloco }}</span> }
            </dd>
          </dl>
          @if (!c.canReadReason) { <p class="ui-mute small" data-test="reason-hidden">{{ 'offboarding.reason.hidden' | transloco }}</p> }
        </section>
        <app-exit-interview-panel [card]="c" [reference]="reference()" (changed)="reload()" />
      </div>

      <div class="tabs" role="tablist">
        @for (t of tabs; track t) {
          <button class="tab" type="button" role="tab" [attr.aria-selected]="tab() === t" (click)="tab.set(t)" [attr.data-test]="'tab-' + t">{{ 'offboarding.tabs.' + t | transloco }}</button>
        }
      </div>
      @switch (tab()) {
        @case ('plan') { <app-exit-plan [card]="c" [reference]="reference()" (changed)="reload()" /> }
        @case ('history') { <app-exit-history [caseId]="c.id" /> }
      }

      @switch (dialog()) {
        @case ('edit') { <app-exit-edit-dialog [card]="c" (saved)="onSaved($event, 'offboarding.edit.saved')" (closed)="dialog.set(null)" /> }
        @case ('confirm') { <app-exit-confirm-dialog [card]="c" (saved)="onSaved($event, 'offboarding.confirm.done')" (closed)="dialog.set(null)" /> }
        @case ('reason') {
          @if (reference(); as ref) { <app-exit-reason-dialog [card]="c" [reference]="ref" (saved)="onSaved($event, 'offboarding.reason.saved')" (closed)="dialog.set(null)" /> }
        }
        @case ('cancel') {
          <app-reason-dialog [title]="'offboarding.case.cancelTitle' | transloco" [message]="'offboarding.case.cancelText' | transloco" [label]="'offboarding.case.cancelReason' | transloco"
                             [confirmLabel]="'offboarding.case.cancel' | transloco" [danger]="true" (confirmed)="cancel($event)" (closed)="dialog.set(null)" />
        }
        @case ('close') {
          <app-reason-dialog [title]="'offboarding.case.closeTitle' | transloco" [message]="(c.managerConfirmedAt ? 'offboarding.case.closeText' : 'offboarding.case.closeTextNoRehire') | transloco" [withText]="false"
                             [confirmLabel]="'offboarding.case.close' | transloco" (confirmed)="close()" (closed)="dialog.set(null)" />
        }
        @case ('order') {
          <app-reason-dialog [title]="'offboarding.actions.orderTitle' | transloco" [message]="'offboarding.actions.orderText' | transloco" [withText]="false"
                             [confirmLabel]="'offboarding.actions.orderDo' | transloco" (confirmed)="orderAck()" (closed)="dialog.set(null)" />
        }
        @case ('settlement') {
          <app-exit-ack-dialog kind="settlement" [caseId]="c.id" (saved)="onSaved($event, 'offboarding.actions.settlementDone')" (closed)="dialog.set(null)" />
        }
        @case ('archive') {
          <app-exit-ack-dialog kind="archive" [caseId]="c.id" (saved)="onSaved($event, 'offboarding.actions.archiveDone')" (closed)="dialog.set(null)" />
        }
      }
    }
  `,
  styles: `${ONBOARDING_STYLES}
    :host { display: block; }
    .head { display: flex; gap: 12px; align-items: center; margin-bottom: 16px; }
    .avatar { width: 40px; height: 40px; border-radius: 50%; background: var(--ui-acc-2); color: var(--ui-acc); display: grid; place-items: center; font-weight: 600; flex-shrink: 0; }
    .crumbs { font-size: 12px; color: var(--ui-mute); margin-bottom: 2px; }
    h1 { font-size: 18px; letter-spacing: -0.01em; font-weight: 600; margin: 0; }
    .sub { color: var(--ui-mute); font-size: 13px; margin: 0; }
    .step { background: var(--ui-acc-2); color: var(--ui-acc); }
    .steps { display: grid; grid-template-columns: repeat(5, 1fr); gap: 12px; margin-bottom: 16px; }
    .step-card { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 10px 12px; display: flex; gap: 10px; align-items: center; font-size: 13px; background: var(--ui-bg); }
    .step-card[data-status='in_progress'] { border-color: var(--ui-acc-3); }
    .ico { width: 26px; height: 26px; border-radius: 50%; display: grid; place-items: center; background: var(--ui-bg-3); color: var(--ui-mute); flex-shrink: 0; }
    .ico.done { background: var(--ui-ok-2); color: var(--ui-ok); }
    .ico.in_progress { background: var(--ui-acc-2); color: var(--ui-acc); }
    .ico.pending { background: var(--ui-warn-2); color: var(--ui-warn); }
    .top { margin-bottom: 16px; }
    .notice { margin: 0 0 12px; }
    .act { display: flex; gap: 12px; align-items: center; padding: 8px 0; border-top: 1px solid var(--ui-line); }
    h2 + .act { border-top: 0; }
    .pre { white-space: pre-wrap; }
    .small { font-size: 12px; margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitPage implements OnInit {
  /** Хлібні крихти повертають у список із тим самим станом (фільтри, довжина) і фокусом на рядку. */
  protected readonly back = inject(ListMemory);
  readonly id = input.required<string>();

  private readonly api = inject(OffboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  protected readonly features = inject(OffboardingFeatures);
  protected readonly perms = PERMISSIONS;

  protected readonly card = signal<ExitCardDto | null>(null);
  protected readonly notFound = signal(false);
  protected readonly tab = signal<Tab>('plan');
  protected readonly tabs: Tab[] = ['plan', 'history'];
  protected readonly dialog = signal<Dialog | null>(null);
  protected readonly busy = signal(false);
  protected readonly initials = initials;
  protected readonly n = num;
  protected readonly reference = this.features.reference;
  protected readonly active = computed(() => EXIT_ACTIVE.includes(this.card()?.status ?? ''));
  /** Документи передають після останнього дня, зокрема в уже закритій справі. */
  protected readonly canArchive = computed(() => ['separated', 'closed'].includes(this.card()?.status ?? ''));
  protected readonly statusTone = computed(() => EXIT_STATUS_TONE[this.card()?.status ?? ''] ?? 'neutral');

  ngOnInit(): void {
    void this.features.load();
    this.reload();
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.reload());
  }

  protected stepIcon(status: string): 'check' | 'clock' | 'arrow-right' | 'info' {
    return status === 'done' ? 'check' : status === 'in_progress' ? 'clock' : status === 'pending' ? 'arrow-right' : 'info';
  }

  protected reasonTitle(code: string | null): string { return code ? (this.reference()?.reasons.find((r) => r.code === code)?.title ?? code) : '—'; }
  protected basisTitle(code: string | null): string { return code ? (this.reference()?.legalBases.find((b) => b.code === code)?.title ?? code) : '—'; }

  protected reload(): void {
    this.api.getExitCase({ id: this.id() }).subscribe({
      next: (c) => { this.card.set(c); this.notFound.set(false); },
      error: (e: unknown) => { if (e instanceof HttpErrorResponse && e.status === 404 && !this.card()) this.notFound.set(true); },
    });
  }

  protected onSaved(c: ExitCardDto, doneKey: string): void {
    this.dialog.set(null);
    this.card.set(c);
    this.toast.success(this.i18n.translate(doneKey));
  }

  protected cancel(reason: string): void { this.run(this.api.cancelExitCase({ id: this.id(), body: { reason } }), 'offboarding.case.cancelled'); }
  protected close(): void { this.run(this.api.closeExitCase({ id: this.id() }), 'offboarding.case.closed'); }
  protected orderAck(): void { this.run(this.api.ackExitOrder({ id: this.id(), body: { fileId: null } }), 'offboarding.actions.orderDone'); }

  private run(call: Observable<ExitCardDto>, doneKey: string): void {
    this.dialog.set(null);
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: (c) => { this.busy.set(false); this.card.set(c); this.toast.success(this.i18n.translate(doneKey)); },
      error: () => { this.busy.set(false); this.reload(); },
    });
  }
}
