import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, NavigationEnd, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrEventCardDto, HrEventStepDto, HrEventsService } from 'api';
import { Observable, filter, map, startWith } from 'rxjs';
import { UiButton, UiDrawer, UiFormField, UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { InboxRoutes } from '../home/inbox-routes';
import { ManagerInbox } from '../manager/manager-common';
import { EventExchanges } from './event-exchanges';
import {
  EVENT_STYLES, STEP_TONE, errorField, errorText, isClosed, problemCode, quiet,
} from './hr-events-common';
import { CompleteForm, CompleteValue } from './step-forms';

/** Коди 409 «стан застарів»: показуємо повідомлення з «Оновити», а не просто помилку. */
const STALE = ['version_conflict', 'invalid_step', 'hr_event_closed', 'step_closed_by_source', 'order_already_propagated'];
type Pending = 'complete' | 'skip' | 'reopen' | 'cancel' | null;
export type PanelTab = 'steps' | 'reconcile' | 'exchanges';

/**
 * Бічна панель події (640 px): кроки зі строками, попередження, джерело й дії. Дії — лише за серверними `actions` картки
 * (`HrEventActionsDto`), права на екрані — лише підказка. Вкладка «Обміни» — тільки з `hradmin.hr-event.handle`.
 * Після дії: нова картка замінює стару, «Вхідні» й лічильник перечитуються, фокус — на результат дії.
 */
@Component({
  selector: 'app-event-panel',
  imports: [TranslocoPipe, RouterLink, KyivDatePipe, UiDrawer, UiButton, UiFormField, UiStatusBadge, CompleteForm, EventExchanges],
  template: `
    <ui-drawer [title]="title()" [subtitle]="subtitle()" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()" data-test="event-panel">
      @if (state() === 'loading') {
        <p class="mute" aria-live="polite" data-test="panel-loading">{{ 'app.loading' | transloco }}</p>
      } @else if (state() === 'notfound') {
        <div class="notice" data-test="panel-notfound"><b>{{ 'hrEvents.panel.notFoundTitle' | transloco }}</b>{{ 'hrEvents.panel.notFound' | transloco }}</div>
      } @else if (state() === 'error') {
        <div class="notice bad" data-test="panel-error"><b>{{ 'hrEvents.panel.errorTitle' | transloco }}</b>{{ 'hrEvents.panel.error' | transloco }}
          <button uiButton size="sm" type="button" (click)="load()" data-test="panel-retry">{{ 'hrEvents.again' | transloco }}</button></div>
      } @else if (card(); as c) {
        <nav class="tabs" [attr.aria-label]="'hrEvents.panel.tabs' | transloco">
          <a [routerLink]="['/hr-events', c.event.id]" [attr.aria-current]="tab() === 'steps' ? 'page' : null" data-test="tab-steps">{{ 'hrEvents.panel.tabSteps' | transloco }}</a>
          @if (hasConfirm()) {
            <a [routerLink]="['/hr-events', c.event.id, 'reconcile']" [attr.aria-current]="tab() === 'reconcile' ? 'page' : null" data-test="tab-reconcile">{{ 'hrEvents.panel.tabReconcile' | transloco }}</a>
          }
          @if (canHandle()) {
            <a [routerLink]="['/hr-events', c.event.id, 'exchanges']" [attr.aria-current]="tab() === 'exchanges' ? 'page' : null" data-test="tab-exchanges">{{ 'hrEvents.panel.tabExchanges' | transloco }}</a>
          }
        </nav>

        @if (result()) {
          <div class="notice ok" role="status" tabindex="-1" data-focus="result" data-test="panel-result">{{ result() }}</div>
        }
        @if (conflict()) {
          <div class="notice bad" role="alert" id="panel-conflict" data-test="panel-conflict">{{ 'hrEvents.errors.' + conflict() | transloco }}
            @if (refreshError()) { <span class="err" data-test="refresh-error">{{ refreshError() }}</span> }
            <button uiButton size="sm" type="button" (click)="refresh()" data-test="panel-refresh">{{ 'hrEvents.refresh' | transloco }}</button></div>
        }

        @switch (tab()) {
          @case ('exchanges') {
            <app-event-exchanges [card]="c" (cardChange)="applyCard($event.card, $event.message)" />
          }
          @case ('reconcile') {
            <section class="stack" data-test="reconcile">
              <dl>
                <dt>{{ 'hrEvents.reconcile.onec' | transloco }}</dt>
                <dd data-test="recon-onec">{{ stepOf(c, 'onec')?.status === 'done' ? ('hrEvents.reconcile.onecDone' | transloco: { ref: stepOf(c, 'onec')?.reference ?? '' }) : ('hrEvents.reconcile.onecNot' | transloco) }}</dd>
                <dt>{{ 'hrEvents.reconcile.copy' | transloco }}</dt>
                <dd data-test="recon-copy">{{ copyState(c) | transloco }}</dd>
              </dl>
              @if (c.event.mismatchCode) {
                <div class="notice warn" data-test="recon-mismatch"><b>{{ 'hrEvents.reconcile.mismatchTitle' | transloco }}</b>{{ 'hrEvents.mismatch.' + c.event.mismatchCode | transloco }}</div>
              }
              @if (c.event.currentStep === 'confirm' && c.actions.canComplete) {
                @if (pending() === 'complete') {
                  <app-complete-form [step]="'confirm'" [stepName]="stepName(c, 'confirm')" [actions]="c.actions" [busy]="busy()" [error]="error()" [errorField]="field()"
                                     (submitted)="complete($event)" (cancelled)="cancelPending()" />
                } @else {
                  <div><button uiButton variant="primary" type="button" (click)="startComplete()" data-test="recon-confirm">{{ 'hrEvents.reconcile.confirm' | transloco }}</button></div>
                }
              } @else if (c.event.currentStep === 'confirm') {
                <div class="notice" data-test="recon-readonly">{{ 'hrEvents.reconcile.noAccess' | transloco }}</div>
              } @else if (!c.event.mismatchCode) {
                <div class="notice" data-test="recon-info">{{ 'hrEvents.reconcile.info' | transloco }}</div>
              }
            </section>
          }
          @default {
            <dl data-test="event-facts">
              <dt>{{ 'hrEvents.panel.person' | transloco }}</dt><dd data-test="fact-person">{{ c.event.personName || '—' }}@if (c.event.positionName) { <span class="mute"> · {{ c.event.positionName }}</span> }</dd>
              <dt>{{ 'hrEvents.panel.department' | transloco }}</dt><dd>{{ c.event.departmentName || '—' }}</dd>
              @if (c.event.targetDepartmentName) { <dt>{{ 'hrEvents.panel.target' | transloco }}</dt><dd>{{ c.event.targetDepartmentName }}@if (c.event.targetPositionName) { · {{ c.event.targetPositionName }} }</dd> }
              <dt>{{ 'hrEvents.panel.effective' | transloco }}</dt><dd>{{ c.event.effectiveDate | kyivDate }}@if (c.temporaryUntil) { <span class="mute"> · {{ 'hrEvents.panel.until' | transloco: { date: (c.temporaryUntil | kyivDate) } }}</span> }</dd>
              <dt>{{ 'hrEvents.panel.handler' | transloco }}</dt><dd data-test="fact-handler">{{ c.event.handlerName || ('hrEvents.panel.noHandler' | transloco) }}</dd>
              <dt>{{ 'hrEvents.panel.source' | transloco }}</dt><dd data-test="fact-source">{{ sourceText(c) }}@if (c.request?.closed) { · <span data-test="source-request-closed">{{ 'hrEvents.panel.requestClosed' | transloco }}</span> }@if (requestUrl(c); as u) { <a [routerLink]="u" class="src-link" data-test="source-request-link">{{ 'hrEvents.panel.openRequest' | transloco }}</a> }</dd>
            </dl>
            @if (c.note) { <p class="small mute" data-test="event-note">{{ c.note }}</p> }
            @for (w of c.event.checks; track w) { <div class="notice warn" data-test="event-check">{{ 'hrEvents.checks.' + w | transloco }}</div> }
            @if (c.sourceStatus === 'cancelled' || c.sourceStatus === 'missing') {
              <div class="notice warn" data-test="source-state">{{ 'hrEvents.source.' + c.sourceStatus | transloco }}</div>
            }
            @if (c.event.mismatchCode) {
              <div class="notice warn" data-test="event-mismatch">{{ 'hrEvents.mismatch.' + c.event.mismatchCode | transloco }}
                <a [routerLink]="['/hr-events', c.event.id, 'reconcile']">{{ 'hrEvents.reconcile.open' | transloco }}</a></div>
            }

            <h3>{{ 'hrEvents.panel.steps' | transloco }}</h3>
            <ol class="steps" data-test="steps">
              @for (s of c.steps; track s.code; let i = $index) {
                <li data-test="step" [attr.data-step]="s.code" [attr.data-status]="s.status">
                  <span class="dot" [class]="'dot ' + s.status" aria-hidden="true">{{ s.status === 'done' ? '✓' : s.status === 'skipped' ? '–' : i + 1 }}</span>
                  <div class="grow">
                    <div class="row"><b>{{ s.name }}</b>
                      <ui-status-badge [tone]="stepTone(s.status)">{{ 'hrEvents.stepStatus.' + s.status | transloco }}</ui-status-badge>
                      @if (s.overdue) { <ui-status-badge tone="bad" data-test="step-overdue">{{ 'hrEvents.overdue' | transloco }}</ui-status-badge> }</div>
                    <div class="small mute">
                      @if (s.dueOn && s.status !== 'done' && s.status !== 'skipped') { {{ 'hrEvents.panel.due' | transloco: { date: (s.dueOn | kyivDate) } }} }
                      @else if (s.status === 'done') { {{ 'hrEvents.panel.doneBy' | transloco: { origin: ('hrEvents.doneOrigin.' + (s.doneOrigin ?? 'manual') | transloco) } }}@if (s.doneAt) { · {{ s.doneAt | kyivDate }} } }
                      @else if (s.status === 'skipped') { {{ 'hrEvents.panel.skipped' | transloco }}: {{ s.skipReason }} }
                      @else if (s.status === 'pending') { {{ 'hrEvents.panel.dueLater' | transloco }} }
                    </div>
                    @if (s.reference) { <div class="small" data-test="step-reference">{{ referenceText(s) }}</div> }
                    @if (s.note) { <div class="small mute">{{ 'hrEvents.panel.noteLabel' | transloco }}: {{ s.note }}</div> }
                  </div>
                </li>
              }
            </ol>

            @if (c.accessChange; as a) {
              <p class="small" data-test="access-change">{{ 'hrEvents.access.' + a.status | transloco: { date: ((a.status === 'done' ? a.doneAt : a.dueOn) | kyivDate), name: a.doneByName ?? '' } }}
                @if (a.overdue) { <ui-status-badge tone="bad">{{ 'hrEvents.overdue' | transloco }}</ui-status-badge> }</p>
            }

            @if (!canHandle()) {
              <div class="notice" data-test="readonly">{{ 'hrEvents.panel.readonly' | transloco }}</div>
            } @else {
              @if (c.event.status !== 'done' && c.event.status !== 'cancelled' && c.event.currentStep && stepOf(c, c.event.currentStep)?.status === 'failed') {
                <div class="notice bad" data-test="step-failed">{{ 'hrEvents.panel.failed' | transloco }}
                  <a [routerLink]="['/hr-events', c.event.id, 'exchanges']">{{ 'hrEvents.panel.openExchanges' | transloco }}</a></div>
              } @else if (c.event.currentStep && stepOf(c, c.event.currentStep)?.status === 'waiting_adapter') {
                <div class="notice" data-test="step-waiting">{{ 'hrEvents.panel.waiting' | transloco }}
                  <a [routerLink]="['/hr-events', c.event.id, 'exchanges']">{{ 'hrEvents.panel.openExchanges' | transloco }}</a></div>
              }
              @if (lockedHint(c); as h) { <div class="notice" data-test="reopen-locked">{{ h | transloco }}</div> }

              @switch (pending()) {
                @case ('complete') {
                  @if (c.event.currentStep) {
                    <app-complete-form [step]="c.event.currentStep" [stepName]="stepName(c, c.event.currentStep)" [actions]="c.actions" [busy]="busy()" [error]="error()" [errorField]="field()"
                                       [waiting]="stepOf(c, c.event.currentStep)?.status === 'waiting_adapter'" (submitted)="complete($event)" (cancelled)="cancelPending()" />
                  }
                }
                @case ('skip') {
                  <fieldset data-test="skip-form">
                    <legend>{{ 'hrEvents.skip.title' | transloco }}</legend>
                    <ui-form-field #sf [label]="'hrEvents.skip.reason' | transloco" [required]="true">
                      <textarea [id]="sf.controlId" rows="3" maxlength="2000" [value]="reason()" (input)="reason.set($any($event.target).value); error.set('')"
                                [attr.aria-invalid]="error() ? 'true' : null" [attr.aria-describedby]="error() ? 'action-error' : null" data-test="reason"></textarea>
                    </ui-form-field>
                    @if (error()) { <p class="err" id="action-error" role="alert" data-test="action-error">{{ error() }}</p> }
                    <div class="row">
                      <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="skip()" data-test="skip-confirm">{{ 'hrEvents.skip.confirm' | transloco }}</button>
                      <button uiButton variant="ghost" type="button" (click)="cancelPending()" data-test="skip-cancel">{{ 'app.cancel' | transloco }}</button>
                    </div>
                  </fieldset>
                }
                @case ('cancel') {
                  <fieldset data-test="cancel-form">
                    <legend>{{ 'hrEvents.cancel.title' | transloco }}</legend>
                    <ui-form-field #cc [label]="'hrEvents.cancel.reason' | transloco" [required]="true">
                      <textarea [id]="cc.controlId" rows="3" maxlength="2000" [value]="reason()" (input)="reason.set($any($event.target).value); error.set('')"
                                [attr.aria-invalid]="error() ? 'true' : null" [attr.aria-describedby]="error() ? 'action-error' : null" data-test="reason"></textarea>
                    </ui-form-field>
                    @if (error()) { <p class="err" id="action-error" role="alert" data-test="action-error">{{ error() }}</p> }
                    <div class="row">
                      <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="cancelEvent()" data-test="cancel-confirm">{{ 'hrEvents.cancel.confirm' | transloco }}</button>
                      <button uiButton variant="ghost" type="button" (click)="cancelPending()" data-test="cancel-back">{{ 'app.cancel' | transloco }}</button>
                    </div>
                  </fieldset>
                }
                @case ('reopen') {
                  <fieldset data-test="reopen-form">
                    <legend>{{ 'hrEvents.reopen.title' | transloco }}</legend>
                    <p class="small">{{ 'hrEvents.reopen.text' | transloco: { step: stepName(c, c.actions.reopenStep ?? '') } }}</p>
                    @if (error()) { <p class="err" id="action-error" role="alert" data-test="action-error">{{ error() }}</p> }
                    <div class="row">
                      <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="reopen()" data-test="reopen-confirm" [attr.aria-describedby]="error() ? 'action-error' : null">{{ 'hrEvents.reopen.confirm' | transloco }}</button>
                      <button uiButton variant="ghost" type="button" (click)="cancelPending()" data-test="reopen-cancel">{{ 'app.cancel' | transloco }}</button>
                    </div>
                  </fieldset>
                }
                @default {
                  @if (error()) { <p class="err" id="action-error" role="alert" data-test="action-error">{{ error() }}</p> }
                  <div class="row" data-test="actions">
                    @if (c.actions.canClaim) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="claim()" data-test="act-claim" [attr.aria-describedby]="error() ? 'action-error' : null">{{ 'hrEvents.actions.claim' | transloco }}</button> }
                    @if (c.actions.canComplete) { <button uiButton variant="primary" type="button" (click)="startComplete()" data-test="act-complete">{{ 'hrEvents.actions.complete' | transloco }}</button> }
                    @if (c.actions.canSkip) { <button uiButton type="button" (click)="start('skip')" data-test="act-skip">{{ 'hrEvents.actions.skip' | transloco }}</button> }
                    @if (c.actions.reopenStep) { <button uiButton type="button" (click)="start('reopen')" data-test="act-reopen">{{ 'hrEvents.actions.reopen' | transloco }}</button> }
                    @if (c.actions.canCancel) { <button uiButton variant="ghost" type="button" (click)="start('cancel')" data-test="act-cancel">{{ 'hrEvents.actions.cancel' | transloco }}</button> }
                  </div>
                }
              }
            }

            @if (c.history.length) {
              <h3>{{ 'hrEvents.panel.history' | transloco }}</h3>
              <ul class="hist" data-test="history">
                @for (h of c.history.slice(0, 6); track $index) {
                  <li>{{ h.at | kyivDate: true }} · {{ historyLabel(h.kind) }}@if (h.byName) { · {{ h.byName }} }</li>
                }
              </ul>
            }
          }
        }
      }
    </ui-drawer>
  `,
  styles: EVENT_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventPanel {
  /** З маршруту (`withComponentInputBinding`): параметр `:id`. Вкладка — з дочірнього маршруту; вхід `tabOverride` (тести, вбудування) її перекриває. */
  readonly id = input.required<string>();
  readonly tabOverride = input<PanelTab | null>(null);
  /** Картка змінилась (дія виконана): журнал перечитує рядки й плитки. */
  readonly changed = output<void>();
  readonly closed = output<void>();

  private readonly api = inject(HrEventsService);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly inbox = inject(ManagerInbox);
  private readonly routes = inject(InboxRoutes);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  /** `snapshot` дочірнього маршруту ще не виставлено, коли панель створюється кліком по рядку (маршрут активується синхронно): без `?.` конструктор падав. */
  private readonly routeTab = toSignal(this.router.events.pipe(
    filter((e) => e instanceof NavigationEnd), startWith(null),
    map((): PanelTab => { const path = this.route.firstChild?.snapshot?.routeConfig?.path; return path === 'reconcile' || path === 'exchanges' ? path : 'steps'; }),
  ), { initialValue: 'steps' as PanelTab });
  protected readonly tab = computed<PanelTab>(() => this.tabOverride() ?? this.routeTab());
  private seq = 0;

  protected readonly card = signal<HrEventCardDto | null>(null);
  protected readonly state = signal<'loading' | 'ready' | 'notfound' | 'error'>('loading');
  protected readonly pending = signal<Pending>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly field = signal<string | null>(null);
  /** Код застарілого стану (409): повідомлення й «Оновити». */
  protected readonly conflict = signal<string | null>(null);
  protected readonly refreshError = signal('');
  protected readonly result = signal('');
  protected readonly reason = signal('');

  /** Вкладка «Обміни» лише для виконавців (право `.handle`): ні вкладки, ні запитів журналу обмінів в інших. */
  protected readonly canHandle = computed(() => this.auth.hasPermission(PERMISSIONS.hrEventHandle));
  protected readonly hasConfirm = computed(() => !!this.card()?.steps.some((s) => s.code === 'confirm'));
  protected readonly title = computed(() => {
    const c = this.card();
    return c ? `${c.event.number} · ${c.event.kindName}` : this.i18n.translate('hrEvents.panel.title');
  });
  protected readonly subtitle = computed(() => {
    const c = this.card();
    return c ? this.i18n.translate(`hrEvents.status.${c.event.status}`) : null;
  });
  protected readonly stepTone = (s: string) => STEP_TONE[s] ?? 'neutral';

  constructor() {
    // Інша подія (J/K чи перехід за посиланням) — чиста панель.
    effect(() => {
      this.id();
      untracked(() => { this.card.set(null); this.reset(); this.result.set(''); this.load(); });
    });
  }

  protected load(): void {
    const seq = ++this.seq;
    this.state.set('loading');
    this.api.getHrEvent({ id: this.id() }, quiet()).subscribe({
      next: (c) => { if (seq !== this.seq) return; this.card.set(c); this.state.set('ready'); this.conflict.set(null); },
      error: (e) => { if (seq !== this.seq) return; this.state.set(e?.status === 404 || e?.status === 403 ? 'notfound' : 'error'); },
    });
  }

  protected refresh(): void {
    const seq = ++this.seq;
    this.refreshError.set('');
    this.api.getHrEvent({ id: this.id() }, quiet()).subscribe({
      next: (c) => {
        if (seq !== this.seq) return;
        this.conflict.set(null);
        this.error.set('');
        this.card.set(c);
        this.changed.emit();
        this.focusSoon('[data-focus="result"]', 'h2');
      },
      error: (e) => {
        if (seq !== this.seq) return;
        this.refreshError.set(errorText(e, this.i18n));
        this.focusSoon('[data-test="refresh-error"]', '[data-test="panel-refresh"]');
      },
    });
  }

  protected stepOf(c: HrEventCardDto, code: string): HrEventStepDto | undefined { return c.steps.find((s) => s.code === code); }
  protected stepName(c: HrEventCardDto, code: string): string { return this.stepOf(c, code)?.name ?? code; }
  protected historyLabel(kind: string): string {
    const key = `hrEvents.history.${kind}`;
    const t = this.i18n.translate(key);
    return t === key ? kind : t;
  }

  protected referenceText(s: HrEventStepDto): string {
    const date = s.referenceDate ? s.referenceDate.split('-').reverse().join('.') : '';
    return this.i18n.translate(s.code === 'onec' ? (date ? 'hrEvents.panel.orderFrom' : 'hrEvents.panel.order') : 'hrEvents.panel.document', { ref: s.reference, date });
  }

  /**
   * Запит-джерело (J-6): `request` сервер віддає лише тому, хто може відкрити запит (Q-260); посилання — ще й з відкритим модулем запитів.
   */
  protected requestUrl(c: HrEventCardDto): string | null {
    if (!c.request) return null;
    const t = this.routes.resolve(`/hr-requests/${c.request.id}`);
    return t.state === 'open' ? t.url : null;
  }

  protected sourceText(c: HrEventCardDto): string {
    if (c.request) return this.i18n.translate('hrEvents.panel.sourceOf.request', { ref: c.request.number });
    // `sourceRef` запиту — службовий ключ (`hradmin.hr_request:{guid}`), не номер: людині його не показуємо (Q-260).
    if (c.sourceRef && !(c.event.origin === 'request' && c.sourceRef.startsWith('hradmin.hr_request:'))) return this.i18n.translate(`hrEvents.panel.sourceOf.${c.event.origin}`, { ref: c.sourceRef });
    return this.i18n.translate(`hrEvents.origin.${c.event.origin}`);
  }

  protected copyState(c: HrEventCardDto): string {
    const confirm = this.stepOf(c, 'confirm');
    if (c.event.mismatchCode) return 'hrEvents.reconcile.copyMismatch';
    return confirm?.status === 'done' ? 'hrEvents.reconcile.copyDone' : 'hrEvents.reconcile.copyWait';
  }

  /** Повернення недоступне, бо останній закритий крок зафіксовано не вручну (наказ з 1С чи джерело). */
  protected lockedHint(c: HrEventCardDto): string | null {
    if (isClosed(c.event.status) || c.actions.reopenStep) return null;
    const last = [...c.steps].reverse().find((s) => s.status === 'done' || s.status === 'skipped');
    if (!last || !last.doneOrigin || last.doneOrigin === 'manual') return null;
    return c.event.origin === 'onboarding' ? 'hrEvents.reopen.lockedOnboarding' : 'hrEvents.reopen.lockedOnec';
  }

  // ---- дії ----
  private reset(): void { this.pending.set(null); this.error.set(''); this.field.set(null); this.conflict.set(null); this.reason.set(''); this.busy.set(false); }
  protected cancelPending(): void { this.reset(); this.focusSoon('[data-test="actions"] button', '[data-test="recon-confirm"]', 'h2'); }
  protected start(p: Pending): void { this.reset(); this.pending.set(p); this.result.set(''); this.focusSoon('fieldset textarea', 'fieldset button'); }
  protected startComplete(): void { this.reset(); this.pending.set('complete'); this.result.set(''); }

  protected claim(): void { this.run((c) => this.api.claimHrEvent({ id: c.event.id, body: { version: c.version } }, quiet()), 'hrEvents.result.claimed'); }

  protected complete(v: CompleteValue): void {
    this.run((c) => this.api.completeHrEventStep({
      id: c.event.id, code: c.event.currentStep ?? '', body: { version: c.version, reference: v.reference, referenceDate: v.referenceDate, note: v.note },
    }, quiet()), 'hrEvents.result.completed');
  }

  protected skip(): void {
    const reason = this.reason().trim();
    if (!reason) { this.error.set(this.i18n.translate('hrEvents.errors.reason_required')); return; }
    this.run((c) => this.api.skipHrEventStep({ id: c.event.id, code: c.event.currentStep ?? 'docnet', body: { version: c.version, reason } }, quiet()), 'hrEvents.result.skipped');
  }

  protected reopen(): void {
    this.run((c) => this.api.reopenHrEventStep({ id: c.event.id, code: c.actions.reopenStep ?? '', body: { version: c.version } }, quiet()), 'hrEvents.result.reopened');
  }

  protected cancelEvent(): void {
    const reason = this.reason().trim();
    if (!reason) { this.error.set(this.i18n.translate('hrEvents.errors.reason_required')); return; }
    this.run((c) => this.api.cancelHrEvent({ id: c.event.id, body: { version: c.version, reason } }, quiet()), 'hrEvents.result.cancelled');
  }

  private run(call: (c: HrEventCardDto) => Observable<HrEventCardDto>, message: string): void {
    const c = this.card();
    if (!c || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.field.set(null);
    call(c).subscribe({
      next: (next) => { this.reset(); this.applyCard(next, message); },
      error: (e) => {
        this.busy.set(false);
        const code = problemCode(e);
        if (code && STALE.includes(code)) { this.conflict.set(code); this.focusSoon('#panel-conflict'); return; }
        if (code === 'hr_event_not_found') { this.state.set('notfound'); return; }
        this.error.set(errorText(e, this.i18n));
        this.field.set(errorField(code));
        this.focusSoon('[aria-invalid="true"]', '#action-error', '[data-test="act-claim"]');
      },
    });
  }

  /** Нова картка від сервера: замінює стару (наступний крок і строк — з відповіді), «Вхідні» й журнал оновлюються. */
  protected applyCard(next: HrEventCardDto, messageKey: string): void {
    this.seq++; // відповідь застарілого читання вже не перекриє нову картку
    this.card.set(next);
    // Подія закрила запит-джерело: номер і статус дає сервер (лише тому, хто може відкрити запит).
    const closed = next.event.status === 'done' && next.request?.closed ? next.request.number : null;
    this.result.set(this.i18n.translate(messageKey) + (closed ? `. ${this.i18n.translate('hrEvents.result.requestClosed', { number: closed })}` : ''));
    this.changed.emit();
    void this.inbox.refresh();
    this.focusSoon('[data-focus="result"]', 'h2');
  }

  /** Фокус на першу наявну ціль зі списку (у порядку пріоритету, а не порядку в DOM). */
  private focusSoon(...selectors: string[]): void {
    afterNextRender(() => {
      const el = selectors.map((s) => this.host.nativeElement.querySelector(s) as HTMLElement | null).find((x) => !!x) ?? null;
      // Заголовок панелі не фокусований сам: робимо його ціллю фокуса лише програмно.
      if (el && el.tagName === 'H2' && !el.hasAttribute('tabindex')) el.setAttribute('tabindex', '-1');
      el?.focus();
    }, { injector: this.injector });
  }
}
