import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranCaseDto, VeteranCasePersonDto, VeteranRequestDto, VeteransService } from 'api';
import { UiButton, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiTabs, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ListMemory, listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from '../hr-control/control-common';
import { VeteranHandOverAction, VeteranNextAction, veteranCode } from './veteran-actions';
import { VeteranCaseEdit, VeteranRequestForm, VeteranRequestStatus } from './veteran-case-forms';
import { VeteranCaseHistory } from './veteran-case-history';
import { Attempt, CLOSE_REASONS, DESK_STYLES, REQUEST_TONE, deskError, isOpenRequest, isStale, loadFailure } from './veterans-desk';

type Panel = { kind: 'edit' | 'handOver' | 'close' | 'reopen' | 'newRequest' } | { kind: 'request' | 'status' | 'next'; request: VeteranRequestDto };

/**
 * Уся справа супроводу за кодом. Ім'я й контакти — лише на кнопку «Показати людину» (перегляд пишеться в журнал доступу),
 * далі живуть тільки в пам'яті сторінки.
 */
@Component({
  selector: 'app-veteran-case-card',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDrawer, UiDialog, UiEmptyState, UiFormField, UiStatusBadge, UiTabs,
    VeteranHandOverAction, VeteranNextAction, VeteranCaseEdit, VeteranRequestForm, VeteranRequestStatus, VeteranCaseHistory],
  template: `
    @if (failure(); as f) {
      <ui-empty-state [icon]="f === 'error' ? 'alert' : 'info'" [title]="'veteransDesk.failure.' + f | transloco" [attr.data-test]="'case-' + f">
        @if (f === 'error') { <button uiButton type="button" (click)="load()">{{ 'veteransDesk.retry' | transloco }}</button> }
        <a uiButton variant="ghost" routerLink="/veterans/cases">{{ 'veteransDesk.toCases' | transloco }}</a>
      </ui-empty-state>
    } @else if (card(); as c) {
      <ui-page-header [title]="'veteransDesk.card.title' | transloco: { code: code(c.code) }">
        <a uiButton variant="ghost" routerLink="/veterans/cases" [queryParams]="back">{{ 'veteransDesk.toCases' | transloco }}</a>
        @if (canWrite) {
          @if (closed()) { <button uiButton type="button" (click)="open({ kind: 'reopen' })" data-test="case-reopen">{{ 'veteransDesk.reopen.button' | transloco }}</button> }
          @else {
            <button uiButton type="button" (click)="open({ kind: 'edit' })" data-test="case-edit">{{ 'veteransDesk.edit.button' | transloco }}</button>
            <button uiButton type="button" (click)="open({ kind: 'handOver' })" data-test="case-hand-over">{{ 'veterans.work.handOver.button' | transloco }}</button>
            <button uiButton type="button" (click)="open({ kind: 'close' })" data-test="case-close">{{ 'veteransDesk.close.button' | transloco }}</button>
          }
        }
      </ui-page-header>
      <div class="cols">
        <aside>
          <section class="card">
            <h2>{{ 'veteransDesk.card.person' | transloco }}</h2>
            @if (person(); as p) {
              <dl class="narrow" data-test="case-person">
                <dt>{{ 'veteransDesk.person.fullName' | transloco }}</dt><dd><strong>{{ p.fullName }}</strong></dd>
                <dt>{{ 'veteransDesk.person.position' | transloco }}</dt><dd>{{ p.positionName ?? '—' }}</dd>
                <dt>{{ 'veteransDesk.person.department' | transloco }}</dt><dd>{{ p.departmentName ?? '—' }}</dd>
                <dt>{{ 'veteransDesk.person.workEmail' | transloco }}</dt><dd>{{ p.workEmail ?? '—' }}</dd>
                <dt>{{ 'veteransDesk.fields.deliveryEmail' | transloco }}</dt><dd>{{ p.deliveryEmail ?? '—' }}</dd>
              </dl>
              <div class="row"><button uiButton size="sm" type="button" (click)="person.set(null)" data-test="case-person-hide">{{ 'veteransDesk.person.hide' | transloco }}</button></div>
            } @else {
              <p class="ui-mute">{{ (canReveal ? 'veteransDesk.person.hint' : 'veteransDesk.person.noRight') | transloco }}</p>
              @if (canReveal) { <div class="row"><button uiButton size="sm" type="button" [disabled]="revealing()" (click)="reveal()" data-test="case-person-show">{{ 'veteransDesk.person.show' | transloco }}</button></div> }
              @if (personError()) { <p class="err" role="alert">{{ personError() }}</p> }
            }
          </section>
          <section class="card">
            <h2>{{ 'veteransDesk.card.facts' | transloco }}</h2>
            <dl class="narrow" data-test="case-facts">
              <dt>{{ 'veterans.work.category' | transloco }}</dt><dd>{{ 'veterans.work.categories.' + c.category | transloco }}</dd>
              <dt>{{ 'veterans.work.stage' | transloco }}</dt><dd>{{ 'veterans.work.stages.' + c.stage | transloco }}</dd>
              @if (c.closedOn) { <dt>{{ 'veteransDesk.card.closedOn' | transloco }}</dt><dd>{{ c.closedOn | kyivDate }}, {{ 'veteransDesk.closeReasons.' + c.closeReason | transloco }}</dd> }
              <dt>{{ 'veterans.work.coordinator' | transloco }}</dt><dd>{{ c.coordinator.name }}</dd>
              <dt>{{ 'veteransDesk.fields.department' | transloco }}</dt><dd>{{ c.departmentName ?? '—' }}
                @if (c.employmentEnded) { <ui-status-badge tone="warn">{{ 'veteransDesk.cases.employmentEnded' | transloco }}</ui-status-badge> }</dd>
              <dt>{{ 'veteransDesk.fields.nextMeetingOn' | transloco }}</dt><dd>{{ (c.nextMeetingOn | kyivDate) || '—' }}</dd>
              <dt>{{ 'veteransDesk.fields.preferredContact' | transloco }}</dt><dd>{{ 'veteransDesk.contacts.' + c.preferredContact | transloco }}</dd>
              <dt>{{ 'veterans.work.consentOn' | transloco }}</dt><dd>{{ c.consentGivenOn | kyivDate }}</dd>
              <dt>{{ 'veteransDesk.fields.subscribeShort' | transloco }}</dt><dd>{{ (c.subscribePosts ? 'app.yes' : 'app.no') | transloco }}</dd>
              <dt>{{ 'veteransDesk.card.openedOn' | transloco }}</dt><dd>{{ c.openedOn | kyivDate }}</dd>
            </dl>
          </section>
        </aside>
        <main>
          <ui-tabs [tabs]="tabs()" [selected]="tab()" idPrefix="veteran-case" (selectedChange)="ls.set({ tab: $event })" />
          <div class="panel" role="tabpanel" [id]="'veteran-case-panel-' + tab()" [attr.aria-labelledby]="'veteran-case-tab-' + tab()">
            @if (tab() === 'history') {
              @if (canWrite && !closed()) {
                <form class="form note-form" (submit)="$event.preventDefault(); addNote()">
                  <ui-form-field #nt [label]="'veteransDesk.note.label' | transloco" [error]="noteError()">
                    <textarea [id]="nt.controlId" rows="3" maxlength="2000" [value]="note()" (input)="note.set($any($event.target).value)" data-test="note-text"></textarea>
                  </ui-form-field>
                  @if (c.requests.length) {
                    <ui-form-field #nr [label]="'veteransDesk.note.request' | transloco">
                      <select [id]="nr.controlId" (change)="noteRequest.set($any($event.target).value)">
                        <option value="" [selected]="!noteRequest()">{{ 'veteransDesk.note.wholeCase' | transloco }}</option>
                        @for (r of c.requests; track r.id) { <option [value]="r.id" [selected]="r.id === noteRequest()">№ {{ r.number }} · {{ r.title }}</option> }
                      </select>
                    </ui-form-field>
                  }
                  <div class="row"><button uiButton type="submit" [disabled]="noting() || !note().trim()" data-test="note-save">{{ 'veteransDesk.note.save' | transloco }}</button></div>
                </form>
              }
              @for (n of [historyAt()]; track n) { <app-veteran-case-history [caseId]="c.id" [requests]="c.requests" /> }
            } @else {
              @if (canWrite && !closed()) { <div class="row"><button uiButton type="button" (click)="open({ kind: 'newRequest' })" data-test="request-new">{{ 'veteransDesk.request.add' | transloco }}</button></div> }
              @for (r of c.requests; track r.id) {
                <article class="card" data-test="case-request">
                  <div class="row"><strong class="grow">№ {{ r.number }} · {{ r.title }}</strong><ui-status-badge [tone]="tone(r.status)">{{ 'veteransDesk.requestStatuses.' + r.status | transloco }}</ui-status-badge></div>
                  <p class="ui-mute">{{ 'veteransDesk.topics.' + r.topic | transloco }} · {{ 'veteransDesk.request.openedOn' | transloco: { on: (r.openedOn | kyivDate) } }}
                    @if (r.closedOn) { · {{ 'veteransDesk.request.closedOn' | transloco: { on: (r.closedOn | kyivDate) } }} }
                    @if (r.outcome) { · {{ 'veteransDesk.outcomes.' + r.outcome | transloco }} }</p>
                  @if (r.nextAction; as a) {
                    <p>{{ a.text }} · {{ a.assignee?.name ?? a.assigneeLabel }} · {{ a.dueOn | kyivDate }}
                      @if (a.isOverdue) { <ui-status-badge tone="bad">{{ 'home.queue.common.overdue' | transloco }}</ui-status-badge> }</p>
                  } @else if (isOpen(r.status)) { <p class="ui-mute">{{ 'veterans.work.noAction' | transloco }}</p> }
                  @if (canWrite && !closed() && isOpen(r.status)) {
                    <div class="row">
                      <button uiButton size="sm" type="button" (click)="open({ kind: 'next', request: r })" data-test="request-next">{{ 'veterans.work.nextActionText' | transloco }}</button>
                      <button uiButton size="sm" type="button" (click)="open({ kind: 'status', request: r })" data-test="request-status">{{ 'veteransDesk.status.button' | transloco }}</button>
                      <button uiButton size="sm" variant="ghost" type="button" (click)="open({ kind: 'request', request: r })" data-test="request-edit">{{ 'veteransDesk.request.edit' | transloco }}</button>
                    </div>
                  }
                </article>
              } @empty { <ui-empty-state [title]="'veteransDesk.request.empty' | transloco" [description]="'veteransDesk.request.emptyText' | transloco" /> }
            }
          </div>
        </main>
      </div>
      @if (panel(); as p) {
        @switch (p.kind) {
          @case ('edit') { <app-veteran-case-edit [card]="c" (closed)="panel.set(null)" (saved)="replace($event)" (stale)="load()" /> }
          @case ('handOver') {
            <ui-drawer [title]="'veterans.work.handOver.button' | transloco" [subtitle]="code(c.code)" (closed)="panel.set(null)"><app-veteran-hand-over [caseId]="c.id" (done)="changed()" /></ui-drawer>
          }
          @case ('next') {
            <ui-drawer [title]="'veterans.work.nextActionText' | transloco" [subtitle]="code(c.code)" (closed)="panel.set(null)"><app-veteran-next-action [caseId]="c.id" [preferred]="requestOf(p).id" (saved)="changed()" /></ui-drawer>
          }
          @case ('newRequest') { <app-veteran-request-form [caseId]="c.id" (closed)="panel.set(null)" (saved)="changed()" /> }
          @case ('request') { <app-veteran-request-form [caseId]="c.id" [request]="requestOf(p)" (closed)="panel.set(null)" (saved)="changed()" (stale)="load()" /> }
          @case ('status') { <app-veteran-request-status [request]="requestOf(p)" (closed)="panel.set(null)" (saved)="changed()" (stale)="load()" /> }
          @default {
            <ui-dialog [title]="'veteransDesk.' + p.kind + '.title' | transloco: { code: code(c.code) }" (closed)="panel.set(null)">
              <p>{{ 'veteransDesk.' + p.kind + '.text' | transloco }}</p>
              @if (p.kind === 'close') {
                <ui-form-field #cr [label]="'veteransDesk.close.reason' | transloco" [required]="true">
                  <select [id]="cr.controlId" (change)="reason.set($any($event.target).value)" data-test="close-reason">
                    <option value="" disabled [selected]="!reason()">{{ 'veteransDesk.choose' | transloco }}</option>
                    @for (x of reasons; track x) { <option [value]="x" [selected]="x === reason()">{{ 'veteransDesk.closeReasons.' + x | transloco }}</option> }
                  </select>
                </ui-form-field>
              }
              @if (error()) { <p class="err" role="alert" data-test="case-action-error">{{ error() }}</p> }
              <button uiDialogActions uiButton variant="ghost" type="button" (click)="panel.set(null)">{{ 'app.cancel' | transloco }}</button>
              <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy() || (p.kind === 'close' && !reason())" (click)="closeOrReopen(p.kind === 'close')" data-test="case-action-confirm">{{ 'veteransDesk.' + p.kind + '.button' | transloco }}</button>
            </ui-dialog>
          }
        }
      }
    } @else { <p class="ui-mute" aria-live="polite">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: `${DESK_STYLES}
    .cols { display: grid; grid-template-columns: 360px minmax(0, 1fr); gap: 16px; align-items: start; }
    .narrow { grid-template-columns: 130px 1fr; } .panel { padding-top: 12px; } .panel > .row { margin-bottom: 12px; } .grow { flex: 1; } .note-form { margin-bottom: 16px; max-width: 640px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranCaseCard implements OnInit {
  readonly id = input.required<string>();
  private readonly api = inject(VeteransService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly ls = listState('veteran-case', { tab: 'requests' });
  protected readonly back = inject(ListMemory).params('veteran-cases');
  private readonly noteAttempt = new Attempt();

  protected readonly code = veteranCode;
  protected readonly isOpen = isOpenRequest;
  protected readonly reasons = CLOSE_REASONS;
  protected readonly canWrite = this.auth.hasPermission(PERMISSIONS.veteransCaseWrite);
  protected readonly canReveal = this.auth.hasPermission(PERMISSIONS.veteransCaseReveal);
  protected readonly card = signal<VeteranCaseDto | null>(null);
  protected readonly failure = signal<'off' | 'missing' | 'error' | null>(null);
  protected readonly closed = computed(() => this.card()?.stage === 'closed');
  protected readonly tab = computed(() => (this.ls.v('tab') === 'history' ? 'history' : 'requests'));
  protected readonly tabs = computed(() => [
    { key: 'requests', label: this.i18n.translate('veteransDesk.card.requests'), count: this.card()?.requests.length },
    { key: 'history', label: this.i18n.translate('veteransDesk.card.history') },
  ]);
  protected readonly person = signal<VeteranCasePersonDto | null>(null);
  protected readonly revealing = signal(false);
  protected readonly personError = signal('');
  protected readonly panel = signal<Panel | null>(null);
  protected readonly reason = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly note = signal('');
  protected readonly noteRequest = signal('');
  protected readonly noting = signal(false);
  protected readonly noteError = signal('');
  /** Лічильник змін: історія перечитується лише після дії. */
  protected readonly historyAt = signal(0);

  ngOnInit(): void { this.load(); }

  protected tone(status: string) { return REQUEST_TONE[status] ?? 'neutral'; }
  /** Звернення панелі в актуальному стані: після перечитування форма отримує нову версію. */
  protected requestOf(p: Panel): VeteranRequestDto {
    const r = (p as { request: VeteranRequestDto }).request;
    return this.card()?.requests.find((x) => x.id === r.id) ?? r;
  }

  protected load(): void {
    this.failure.set(null);
    this.api.getVeteranCase({ id: this.id() }, quiet()).subscribe({
      next: (c) => this.card.set(c),
      error: (e: unknown) => { this.card.set(null); this.person.set(null); this.panel.set(null); this.failure.set(loadFailure(e)); },
    });
  }

  protected reveal(): void {
    if (this.revealing()) return;
    this.revealing.set(true);
    this.personError.set('');
    this.api.readVeteranCasePerson({ id: this.id() }, quiet()).subscribe({
      next: (p) => { this.revealing.set(false); this.person.set(p); },
      error: (e: unknown) => { this.revealing.set(false); this.personError.set(deskError(this.i18n, e)); },
    });
  }

  protected open(p: Panel): void { this.reason.set(''); this.error.set(''); this.panel.set(p); }

  protected replace(c: VeteranCaseDto): void { this.panel.set(null); this.card.set(c); this.person.set(null); this.historyAt.update((n) => n + 1); }

  protected changed(): void { this.panel.set(null); this.historyAt.update((n) => n + 1); this.load(); }

  protected closeOrReopen(close: boolean): void {
    const c = this.card();
    if (!c || this.busy() || (close && !this.reason())) return;
    this.busy.set(true);
    this.error.set('');
    const call = close
      ? this.api.closeVeteranCase({ id: c.id, body: { version: c.version, reason: this.reason() } }, quiet())
      : this.api.reopenVeteranCase({ id: c.id, body: { version: c.version } }, quiet());
    call.subscribe({
      next: (r) => { this.busy.set(false); this.toast.success(this.i18n.translate(close ? 'veteransDesk.close.done' : 'veteransDesk.reopen.done')); this.replace(r); },
      error: (e: unknown) => { this.busy.set(false); this.error.set(deskError(this.i18n, e)); if (isStale(e)) this.load(); },
    });
  }

  protected addNote(): void {
    const text = this.note().trim();
    if (!text || this.noting()) return;
    const body = { text, requestId: this.noteRequest() || null };
    this.noting.set(true);
    this.noteError.set('');
    this.api.addVeteranCaseNote({ id: this.id(), 'Idempotency-Key': this.noteAttempt.keyFor(body), body }, quiet()).subscribe({
      next: () => {
        this.noteAttempt.done();
        this.noting.set(false);
        this.note.set('');
        this.toast.success(this.i18n.translate('veteransDesk.note.done'));
        this.historyAt.update((n) => n + 1);
      },
      error: (e: unknown) => { this.noting.set(false); this.noteError.set(deskError(this.i18n, e)); },
    });
  }
}
