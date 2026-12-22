import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MyLeaveIntentDto, OffboardingService } from 'api';
import { UiButton, UiDateInput, UiDialog, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { FORM_STYLES, isOff, problemText, quiet } from '../../engagement/engagement-common';

/** «Конфіденційно до HR»: працівник каже HR-партнеру, що думає про звільнення. Хто саме це прочитає, видно до надсилання. */
@Component({
  selector: 'app-my-leave-intent',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDateInput, UiDialog, UiEmptyState, UiFormField, UiStatusBadge],
  template: `
    <ui-page-header [title]="'leaveIntent.my.title' | transloco" [subtitle]="'leaveIntent.my.subtitle' | transloco" />
    @if (off()) { <ui-empty-state icon="info" [title]="'engagement.off' | transloco" data-test="intent-off" /> }
    @else if (failed()) { <ui-empty-state icon="alert" [title]="'engagement.failed' | transloco"><button uiButton type="button" (click)="load()">{{ 'engagement.retry' | transloco }}</button></ui-empty-state> }
    @else if (mine(); as m) {
      <div class="box form">
        @if (m.recipients.length) {
          <p class="who" data-test="intent-recipients">{{ 'leaveIntent.my.recipients' | transloco }} <b>{{ m.recipients.join(', ') }}</b>. {{ 'leaveIntent.my.notManager' | transloco }}</p>
        }
        @if (m.current; as c) {
          <div class="row"><ui-status-badge [tone]="c.status === 'new' ? 'accent' : 'ok'">{{ 'leaveIntent.my.st.' + c.status | transloco }}</ui-status-badge><span class="hint">{{ 'leaveIntent.my.sentAt' | transloco: { date: (c.submittedAt | kyivDate: true) } }}</span></div>
          @if (c.message) { <p class="msg" data-test="intent-message">{{ c.message }}</p> }
          @if (c.plannedOn) { <p class="hint">{{ 'leaveIntent.planned' | transloco }}: {{ c.plannedOn | kyivDate }}</p> }
          <p class="hint">{{ 'leaveIntent.my.next' | transloco }}</p>
          <div class="row"><button uiButton type="button" (click)="withdrawing.set(true)" data-test="intent-withdraw">{{ 'leaveIntent.my.withdraw' | transloco }}</button></div>
        } @else if (m.recipients.length) {
          <form class="form" (submit)="$event.preventDefault(); send()">
            <p class="hint">{{ 'leaveIntent.my.what' | transloco }}</p>
            <ui-form-field #t [label]="'leaveIntent.my.message' | transloco" [hint]="'leaveIntent.my.messageHint' | transloco">
              <textarea [id]="t.controlId" rows="5" maxlength="2000" [value]="message()" (input)="message.set($any($event.target).value)" data-test="intent-text"></textarea>
            </ui-form-field>
            <ui-form-field #d [label]="'leaveIntent.my.planned' | transloco" class="date"><ui-date-input [inputId]="d.controlId" [value]="planned()" (valueChange)="planned.set($event)" /></ui-form-field>
            <div class="row"><button uiButton variant="primary" type="submit" [disabled]="busy()" data-test="intent-send">{{ 'leaveIntent.my.send' | transloco }}</button></div>
          </form>
        } @else { <ui-empty-state icon="info" [title]="'leaveIntent.my.nobody' | transloco" [description]="'leaveIntent.my.nobodyText' | transloco" data-test="intent-nobody" /> }
        @if (error()) { <p class="error" role="alert" data-test="intent-error">{{ error() }}</p> }
      </div>
    } @else { <p class="hint" role="status">{{ 'app.loading' | transloco }}</p> }
    @if (withdrawing()) {
      <ui-dialog [title]="'leaveIntent.my.withdrawTitle' | transloco" (closed)="withdrawing.set(false)">
        <p>{{ 'leaveIntent.my.withdrawText' | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="withdrawing.set(false)">{{ 'app.back' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy()" (click)="withdraw()" data-test="intent-withdraw-yes">{{ 'leaveIntent.my.withdraw' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: [FORM_STYLES, `
    .box { max-width: 680px; border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 20px; }
    .who { margin: 0; font-size: 13px; background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 10px 12px; } .msg { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; font-size: 14px; } .date { max-width: 260px; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyLeaveIntent {
  private readonly api = inject(OffboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly mine = signal<MyLeaveIntentDto | null>(null);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly message = signal('');
  protected readonly planned = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly withdrawing = signal(false);

  constructor() { this.load(); }

  protected load(): void {
    this.failed.set(false);
    this.api.getMyLeaveIntent({}, quiet()).subscribe({ next: (m) => this.mine.set(m), error: (e: unknown) => { this.off.set(isOff(e)); this.failed.set(!isOff(e)); } });
  }

  protected send(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.api.submitLeaveIntent({ body: { message: this.message().trim() || null, plannedOn: this.planned() || null } }, quiet()).subscribe({
      next: (m) => { this.busy.set(false); this.mine.set(m); this.message.set(''); this.planned.set(''); this.toast.success(this.i18n.translate('leaveIntent.my.sent')); },
      error: (e: unknown) => { this.busy.set(false); this.error.set(problemText(this.i18n, e)); },
    });
  }

  protected withdraw(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.withdrawLeaveIntent({}, quiet()).subscribe({
      next: () => { this.busy.set(false); this.withdrawing.set(false); this.toast.success(this.i18n.translate('leaveIntent.my.withdrawn')); this.load(); },
      error: (e: unknown) => { this.busy.set(false); this.withdrawing.set(false); this.error.set(problemText(this.i18n, e)); this.load(); },
    });
  }
}
