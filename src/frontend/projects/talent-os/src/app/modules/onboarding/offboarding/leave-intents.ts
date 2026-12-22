import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { LeaveIntentDto, LeaveIntentRowDto, OffboardingService } from 'api';
import { map, distinctUntilChanged } from 'rxjs';
import { UiButton, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { FORM_STYLES, MANAGER_STYLES, isOff, problemText, quiet } from '../../engagement/engagement-common';

/** «Конфіденційні звернення» HR-партнера: хто думає про звільнення. Текст видно лише в картці; кожне відкриття записується в журнал доступу. */
@Component({
  selector: 'app-leave-intents',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDrawer, UiEmptyState, UiFormField, UiStatusBadge],
  template: `
    <ui-page-header [title]="'leaveIntent.title' | transloco" [subtitle]="'leaveIntent.subtitle' | transloco" />
    @if (off()) { <ui-empty-state icon="info" [title]="'engagement.off' | transloco" data-test="intents-off" /> }
    @else {
      <div class="ui-filters"><div class="ui-seg" role="group" [attr.aria-label]="'leaveIntent.which' | transloco">
        <button type="button" [attr.aria-pressed]="!closedOnly()" (click)="show(false)" data-test="intents-open">{{ 'leaveIntent.open' | transloco }}</button>
        <button type="button" [attr.aria-pressed]="closedOnly()" (click)="show(true)" data-test="intents-closed">{{ 'leaveIntent.closed' | transloco }}</button>
      </div></div>
      @if (failed()) { <ui-empty-state icon="alert" [title]="'engagement.failed' | transloco"><button uiButton type="button" (click)="load()">{{ 'engagement.retry' | transloco }}</button></ui-empty-state> }
      @else if (items(); as list) {
        @if (list.length) {
          <table class="t" data-test="intents">
            <thead><tr>@for (h of ['person', 'department', 'submitted', 'planned', 'status', 'who']; track h) { <th scope="col">{{ 'leaveIntent.col.' + h | transloco }}</th> }</tr></thead>
            <tbody>
              @for (i of list; track i.id) {
                <tr><td><button class="linkbtn title" type="button" (click)="open(i.id)" data-test="intent-open">{{ i.fullName }}</button><span class="mute small sub">{{ i.positionName }}</span></td>
                  <td>{{ i.departmentName }}</td><td>{{ i.submittedAt | kyivDate: true }}</td><td>{{ i.plannedOn ? (i.plannedOn | kyivDate) : '—' }}</td>
                  <td><ui-status-badge [tone]="i.status === 'new' ? 'warn' : i.status === 'in_work' ? 'accent' : 'neutral'">{{ (i.outcome ? 'leaveIntent.outcome.' + i.outcome : 'leaveIntent.st.' + i.status) | transloco }}</ui-status-badge></td><td>{{ i.takenByName ?? '—' }}</td></tr>
              }
            </tbody>
          </table>
        } @else { <ui-empty-state icon="info" [title]="(closedOnly() ? 'leaveIntent.emptyClosed' : 'leaveIntent.empty') | transloco" data-test="intents-empty" /> }
        <p class="mute small">{{ 'leaveIntent.logged' | transloco }}</p>
      } @else { <p class="mute" role="status">{{ 'app.loading' | transloco }}</p> }
    }
    @if (card(); as c) {
      <ui-drawer [title]="c.intent.fullName" [width]="560" (closed)="close()">
        <div class="form">
          <p class="hint">{{ c.intent.positionName }}, {{ c.intent.departmentName }}. {{ 'leaveIntent.col.submitted' | transloco }}: {{ c.intent.submittedAt | kyivDate: true }}</p>
          <p class="msg" data-test="intent-body">{{ c.message || ('leaveIntent.noMessage' | transloco) }}</p>
          @if (c.intent.plannedOn) { <p class="hint">{{ 'leaveIntent.planned' | transloco }}: {{ c.intent.plannedOn | kyivDate }}</p> }
          @if (c.intent.status === 'closed') {
            <p class="hint">{{ 'leaveIntent.result' | transloco }}: <b>{{ 'leaveIntent.outcome.' + c.intent.outcome | transloco }}</b></p>
            @if (c.note) { <p class="msg">{{ c.note }}</p> }
          } @else {
            <p class="notice">{{ 'leaveIntent.keepSecret' | transloco }}</p>
            <ui-form-field #o [label]="'leaveIntent.result' | transloco">
              <select [id]="o.controlId" (change)="outcome.set($any($event.target).value)" data-test="intent-outcome">
                <option value="">{{ 'engagement.choose' | transloco }}</option>
                @for (x of ['stayed', 'leaving', 'other']; track x) { <option [value]="x" [selected]="x === outcome()">{{ 'leaveIntent.outcome.' + x | transloco }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #n [label]="'leaveIntent.note' | transloco" [hint]="'leaveIntent.noteHint' | transloco"><textarea [id]="n.controlId" rows="4" maxlength="2000" [value]="note()" (input)="note.set($any($event.target).value)"></textarea></ui-form-field>
            @if (outcome() === 'leaving') { <p class="hint" data-test="intent-leaving">{{ 'leaveIntent.leavingHint' | transloco }}</p> }
          }
          @if (error()) { <p class="error" role="alert">{{ error() }}</p> }
        </div>
        <div uiDrawerActions class="row">
          @if (c.intent.status === 'new') { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="take(c.intent.id)" data-test="intent-take">{{ 'leaveIntent.take' | transloco }}</button> }
          @if (c.intent.status !== 'closed') { <button uiButton type="button" [disabled]="busy() || !outcome()" (click)="finish(c.intent.id)" data-test="intent-close">{{ 'leaveIntent.finish' | transloco }}</button> }
        </div>
      </ui-drawer>
    }
  `,
  styles: [MANAGER_STYLES, FORM_STYLES, `.title { font-size: 13px; text-align: left; } .sub { display: block; } .msg { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; font-size: 14px; } .notice { margin: 0; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LeaveIntents {
  private readonly api = inject(OffboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly items = signal<LeaveIntentRowDto[] | null>(null);
  protected readonly card = signal<LeaveIntentDto | null>(null);
  protected readonly closedOnly = signal(false);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly outcome = signal('');
  protected readonly note = signal('');
  protected readonly error = signal('');

  constructor() {
    this.load();
    // Адреса `?id=` — із сповіщення чи «Вхідних».
    this.route.queryParamMap.pipe(map((q) => q.get('id')), distinctUntilChanged(), takeUntilDestroyed()).subscribe((id) => (id ? this.read(id) : this.card.set(null)));
  }

  protected show(closed: boolean): void { this.closedOnly.set(closed); this.items.set(null); this.load(); }
  protected open(id: string): void { void this.router.navigate([], { relativeTo: this.route, queryParams: { id } }); }
  protected close(): void { this.card.set(null); void this.router.navigate([], { relativeTo: this.route, queryParams: {} }); }

  protected load(): void {
    const closed = this.closedOnly();
    this.failed.set(false);
    this.api.listLeaveIntents({ closed }, quiet()).subscribe({
      next: (l) => { if (closed === this.closedOnly()) this.items.set(l); },
      error: (e: unknown) => { this.off.set(isOff(e)); this.failed.set(!isOff(e)); },
    });
  }

  private read(id: string): void {
    this.outcome.set(''); this.note.set(''); this.error.set('');
    this.api.getLeaveIntent({ id }, quiet()).subscribe({ next: (c) => this.card.set(c), error: (e: unknown) => { this.toast.error(problemText(this.i18n, e)); this.close(); } });
  }

  protected take(id: string): void { this.run(this.api.takeLeaveIntent({ id }, quiet()), 'leaveIntent.taken', false); }
  protected finish(id: string): void { this.run(this.api.closeLeaveIntent({ id, body: { outcome: this.outcome(), note: this.note().trim() || null } }, quiet()), 'leaveIntent.finished', true); }

  private run(call: ReturnType<OffboardingService['takeLeaveIntent']>, message: string, close: boolean): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    call.subscribe({
      next: (c) => { this.busy.set(false); this.toast.success(this.i18n.translate(message)); if (close) this.close(); else this.card.set(c); this.load(); },
      error: (e: unknown) => { this.busy.set(false); this.error.set(problemText(this.i18n, e)); this.load(); },
    });
  }
}
