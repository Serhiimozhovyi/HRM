import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CaseCardDto, OnboardingService } from 'api';
import { UiButton, UiEmptyState, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { ACTIVE_CASE, CASE_STATUS_TONE, ONBOARDING_STYLES, initials, num, shortTime } from '../common';
import { CaseEditDialog } from '../dialogs/case-edit-dialog';
import { ReasonDialog } from '../dialogs/reason-dialog';
import { OnboardingFeatures } from '../onboarding-features';
import { PersonPicker } from '../person-picker';
import { CaseAutomation } from './case-automation';
import { CaseHistory } from './case-history';
import { CasePlan } from './case-plan';
import { CaseProbation } from './case-probation';
import { CaseWelcome } from './case-welcome';
import { ListMemory } from '../../../core/list-state';

type Tab = 'plan' | 'welcome' | 'probation' | 'history';

/** «Справа новачка»: шапка, вісім кроків прийому (екран 01), вкладки План / Welcome-лист / Випробувальний термін / Історія. */
@Component({
  selector: 'app-onboarding-case-page',
  imports: [
    RouterLink, TranslocoPipe, UiButton, UiEmptyState, UiIcon, UiStatusBadge, HasPermissionDirective, KyivDatePipe, CaseEditDialog,
    ReasonDialog, PersonPicker, CasePlan, CaseWelcome, CaseProbation, CaseHistory, CaseAutomation,
  ],
  template: `
    @if (notFound()) {
      <ui-empty-state icon="info" [title]="'onboarding.case.notFound' | transloco" [description]="'onboarding.case.notFoundText' | transloco">
        <a uiButton routerLink="/onboarding" [queryParams]="back.params('onboarding-cases')">{{ 'onboarding.list.title' | transloco }}</a>
      </ui-empty-state>
    } @else if (card(); as c) {
      <header class="head">
        <span class="avatar" aria-hidden="true">{{ initials(c.newcomerName) }}</span>
        <div class="grow">
          <div class="crumbs"><a routerLink="/onboarding" [queryParams]="back.params('onboarding-cases')">{{ 'onboarding.list.title' | transloco }}</a> / {{ c.newcomerName }}</div>
          <h1 data-test="case-title">{{ 'onboarding.case.title' | transloco: { name: c.newcomerName } }}</h1>
          <p class="sub">{{ c.positionName }} · {{ c.departmentName }}
            @if (c.startDate) { · {{ 'onboarding.case.start' | transloco }} <span class="ui-mono">{{ c.startDate | kyivDate }}</span> }
            @if (c.mentorName) { · {{ 'onboarding.case.mentor' | transloco }} {{ c.mentorName }} }
          </p>
        </div>
        <ui-status-badge [tone]="statusTone()" data-test="case-status">{{ 'onboarding.status.' + c.status | transloco }}</ui-status-badge>
        <span class="chip step" data-test="step-chip">{{ 'onboarding.case.stepOf' | transloco: { step: currentStep() } }}</span>
        @if (c.status !== 'cancelled') { <a uiButton [routerLink]="['/onboarding', c.id, 'print']" data-test="case-print">{{ 'onboarding.print.open' | transloco }}</a> }
        <button *hasPermission="perms.onboardingCaseWrite" uiButton type="button" (click)="editing.set(true)" data-test="case-edit">{{ 'onboarding.case.edit' | transloco }}</button>
        @if (active() && c.status === 'preboarding' && c.canManage) {
          <button uiButton variant="danger" type="button" (click)="cancelling.set(true)" data-test="case-cancel">{{ 'onboarding.case.cancel' | transloco }}</button>
        }
      </header>

      @if (c.managerMissing && active()) {
        <p class="notice warn" data-test="manager-missing"><ui-icon name="alert" [size]="14" /> {{ (c.canManage ? 'onboarding.case.managerMissingHr' : 'onboarding.case.managerMissing') | transloco }}</p>
      }
      @if (c.positionCheck) { <p class="notice warn" data-test="position-check"><ui-icon name="alert" [size]="14" /> {{ 'onboarding.positionCheck' | transloco }}</p> }
      @if (c.status === 'cancelled') {
        <p class="notice" data-test="cancelled-note"><ui-icon name="info" [size]="14" /> {{ 'onboarding.case.cancelledNote' | transloco: { reason: c.cancelReason ?? '—' } }}</p>
      }

      <div class="steps" data-test="steps">
        @for (s of c.steps; track s.number) {
          <div class="step-card" [attr.data-status]="s.status">
            <span class="ico" [class]="'ico ' + s.status" aria-hidden="true"><ui-icon [name]="stepIcon(s.status)" [size]="14" /></span>
            <div>
              <strong>{{ s.number }}. {{ 'onboarding.steps.' + s.number | transloco }}</strong>
              <div class="ui-mute">{{ 'onboarding.stepStatus.' + s.status | transloco }}</div>
            </div>
          </div>
        }
      </div>

      <div class="grid2 top">
        <section class="card">
          <h2>{{ 'onboarding.case.details' | transloco }}</h2>
          <dl data-test="details">
            <dt>{{ 'onboarding.case.startDate' | transloco }}</dt>
            <dd>@if (c.startDate) { <span class="ui-mono">{{ c.startDate | kyivDate }}</span>@if (c.firstDayTime) {{{ ', ' + shortTime(c.firstDayTime) }}} } @else { <span class="ui-mute">{{ 'onboarding.case.notSet' | transloco }}</span> }</dd>
            <dt>{{ 'onboarding.case.address' | transloco }}</dt><dd>{{ c.workAddress || '—' }}</dd>
            <dt>{{ 'onboarding.case.meetBy' | transloco }}</dt><dd>{{ c.meetBy || '—' }}</dd>
            <dt>{{ 'onboarding.case.probationEnd' | transloco }}</dt><dd class="ui-mono">{{ c.probationEndDate ? (c.probationEndDate | kyivDate) : '—' }}</dd>
            <dt>{{ 'onboarding.case.manager' | transloco }}</dt><dd>{{ c.managerName || ('onboarding.case.noManager' | transloco) }}</dd>
            <dt>{{ 'onboarding.case.mentorLabel' | transloco }}</dt><dd>{{ c.mentorName || '—' }}</dd>
            <dt>{{ 'onboarding.case.template' | transloco }}</dt><dd>{{ c.templateName || '—' }}</dd>
            @if (c.paperMode) { <dt>{{ 'onboarding.case.mode' | transloco }}</dt><dd>{{ 'onboarding.case.paperMode' | transloco }}</dd> }
          </dl>
          @if (active() && c.canEditPlan && !c.canManage) {
            <!-- Керівник справи сам призначає чи змінює наставника; решту полів веде кадровик. -->
            <div class="link-row" data-test="mentor-row">
              <app-person-picker [label]="'onboarding.case.mentorAssign' | transloco" [name]="c.mentorName ?? ''" [(userId)]="mentorUserId" />
              <button uiButton size="sm" type="button" [disabled]="busy() || mentorUserId() === c.mentorUserId" (click)="assignMentor()" data-test="mentor-save">
                {{ 'app.save' | transloco }}</button>
            </div>
          }
        </section>
        <section class="card">
          <h2>{{ 'onboarding.case.contacts' | transloco }}</h2>
          <dl data-test="contacts">
            @if (c.personalEmail !== null) { <dt>{{ 'onboarding.case.personalEmail' | transloco }}</dt><dd>{{ c.personalEmail || '—' }}</dd> }
            <dt>{{ 'onboarding.case.workEmail' | transloco }}</dt><dd data-test="work-email">{{ c.workEmail || '—' }}</dd>
            <dt>{{ 'onboarding.case.account' | transloco }}</dt>
            <dd>
              @if (c.newcomerUserId) { <ui-status-badge tone="ok" data-test="linked">{{ 'onboarding.case.linked' | transloco }}</ui-status-badge> }
              @else { <span class="ui-mute">{{ 'onboarding.case.notLinked' | transloco }}</span> }
            </dd>
          </dl>
          @if (c.status !== 'cancelled' && c.status !== 'completed' && c.status !== 'terminated' && c.canManage) {
            <div class="link-row">
              @if (c.newcomerUserId) {
                <button uiButton size="sm" type="button" (click)="unlink()" data-test="unlink">{{ 'onboarding.case.unlink' | transloco }}</button>
              } @else {
                <app-person-picker [label]="'onboarding.case.linkLabel' | transloco" [hint]="'onboarding.case.linkHint' | transloco" [(userId)]="linkUserId" />
                <button uiButton size="sm" type="button" [disabled]="!linkUserId() || busy()" (click)="link()" data-test="link">{{ 'onboarding.case.link' | transloco }}</button>
              }
            </div>
          }
        </section>
      </div>

      <app-case-automation [card]="c" (updated)="card.set($event)" (stale)="reload()" />

      <div class="tabs" role="tablist">
        @for (t of tabs(); track t) {
          <button class="tab" type="button" role="tab" [attr.aria-selected]="tab() === t" (click)="tab.set(t)" [attr.data-test]="'tab-' + t">{{ 'onboarding.tabs.' + t | transloco }}</button>
        }
      </div>

      @switch (tab()) {
        @case ('plan') { <app-case-plan [card]="c" (changed)="reload()" /> }
        @case ('welcome') { <app-case-welcome [card]="c" (changed)="reload()" /> }
        @case ('probation') { <app-case-probation [card]="c" (changed)="reload()" /> }
        @case ('history') { <app-case-history [caseId]="c.id" /> }
      }

      @if (editing()) { <app-case-edit-dialog [card]="c" (saved)="onSaved($event)" (closed)="editing.set(false)" /> }
      @if (cancelling()) {
        <app-reason-dialog [title]="'onboarding.case.cancelTitle' | transloco" [message]="'onboarding.case.cancelText' | transloco"
                           [label]="'onboarding.case.cancelReason' | transloco" [confirmLabel]="'onboarding.case.cancel' | transloco" [danger]="true"
                           (confirmed)="cancel($event)" (closed)="cancelling.set(false)" />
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
    .steps { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; margin-bottom: 16px; }
    .step-card { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 10px 12px; display: flex; gap: 10px; align-items: center; font-size: 13px; background: var(--ui-bg); }
    .step-card[data-status='in_progress'] { border-color: var(--ui-acc-3); }
    .ico { width: 26px; height: 26px; border-radius: 50%; display: grid; place-items: center; background: var(--ui-bg-3); color: var(--ui-mute); flex-shrink: 0; }
    .ico.done { background: var(--ui-ok-2); color: var(--ui-ok); }
    .ico.in_progress { background: var(--ui-acc-2); color: var(--ui-acc); }
    .ico.pending { background: var(--ui-warn-2); color: var(--ui-warn); }
    .top { margin-bottom: 4px; }
    .link-row { display: flex; gap: 8px; align-items: flex-end; border-top: 1px solid var(--ui-line); padding-top: 10px; }
    .link-row app-person-picker { flex: 1; }
    .notice { margin: 0 0 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CasePage implements OnInit {
  /** Хлібні крихти повертають у список із тим самим станом (фільтри, довжина) і фокусом на рядку. */
  protected readonly back = inject(ListMemory);
  readonly id = input.required<string>();

  private readonly api = inject(OnboardingService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  protected readonly features = inject(OnboardingFeatures);
  protected readonly perms = PERMISSIONS;

  protected readonly card = signal<CaseCardDto | null>(null);
  protected readonly notFound = signal(false);
  protected readonly tab = signal<Tab>('plan');
  protected readonly editing = signal(false);
  protected readonly cancelling = signal(false);
  protected readonly busy = signal(false);
  protected readonly linkUserId = signal<string | null>(null);

  /** Наставник, якого призначає керівник справи (скасування, прив'язку й решту призначень веде кадровик — `card.canManage`). */
  protected readonly mentorUserId = signal<string | null>(null);
  protected readonly initials = initials;
  protected readonly shortTime = shortTime;
  protected readonly active = computed(() => ACTIVE_CASE.includes(this.card()?.status ?? ''));
  protected readonly statusTone = computed(() => CASE_STATUS_TONE[this.card()?.status ?? ''] ?? 'neutral');
  protected readonly currentStep = computed(() => {
    const steps = this.card()?.steps ?? [];
    const first = steps.find((s) => s.status !== 'done' && s.status !== 'unknown');
    return first ? num(first.number) : steps.length;
  });
  /** «Welcome-лист» і «Випробувальний термін» залежать від тоглів: вимкнене не показуємо. */
  protected readonly tabs = computed<Tab[]>(() => {
    const c = this.card();
    const list: Tab[] = ['plan'];
    if (this.auth.hasPermission(PERMISSIONS.onboardingCaseWrite)) list.push('welcome');
    if (this.features.probationOn() && c && c.status !== 'cancelled') list.push('probation');
    list.push('history');
    return list;
  });

  ngOnInit(): void {
    void this.features.load();
    this.reload();
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.reload());
  }

  protected stepIcon(status: string): 'check' | 'clock' | 'arrow-right' | 'info' {
    return status === 'done' ? 'check' : status === 'in_progress' ? 'clock' : status === 'pending' ? 'arrow-right' : 'info';
  }

  protected reload(): void {
    this.api.getOnboardingCase({ id: this.id() }).subscribe({
      next: (c) => { this.card.set(c); this.mentorUserId.set(c.mentorUserId); this.notFound.set(false); },
      error: (e: unknown) => { if (e instanceof HttpErrorResponse && e.status === 404 && !this.card()) this.notFound.set(true); },
    });
  }

  protected onSaved(c: CaseCardDto): void {
    this.editing.set(false);
    this.card.set(c);
    this.toast.success(this.i18n.translate('onboarding.edit.saved'));
  }

  protected cancel(reason: string): void {
    this.cancelling.set(false);
    this.run(this.api.cancelOnboardingCase({ id: this.id(), body: { reason } }), 'onboarding.case.cancelled');
  }

  protected link(): void {
    const userId = this.linkUserId();
    if (!userId) return;
    this.run(this.api.linkOnboardingUser({ id: this.id(), body: { userId } }), 'onboarding.case.linkedDone', () => this.linkUserId.set(null));
  }

  protected assignMentor(): void {
    this.run(this.api.assignOnboardingMentor({ id: this.id(), body: { mentorUserId: this.mentorUserId() } }), 'onboarding.case.mentorAssigned');
  }

  protected unlink(): void { this.run(this.api.unlinkOnboardingUser({ id: this.id() }), 'onboarding.case.unlinkedDone'); }

  private run(call: ReturnType<OnboardingService['cancelOnboardingCase']>, doneKey: string, after?: () => void): void {
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: (c) => { this.busy.set(false); this.card.set(c); this.mentorUserId.set(c.mentorUserId); this.toast.success(this.i18n.translate(doneKey)); after?.(); },
      error: () => { this.busy.set(false); this.reload(); },
    });
  }
}
