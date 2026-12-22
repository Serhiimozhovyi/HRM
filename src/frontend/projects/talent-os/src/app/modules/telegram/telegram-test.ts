import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { NotificationsService, TelegramTestMessageDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { quiet } from '../hr-control/control-common';

/** «Тестовий Telegram» (`notifications.telegram.test`): лише із заглушкою. Надсилає боту повідомлення «від чату» й показує, що надіслав би бот. */
@Component({
  selector: 'app-telegram-test',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiFormField, UiEmptyState],
  template: `
    <ui-page-header [title]="'telegram.test.title' | transloco" [subtitle]="'telegram.test.subtitle' | transloco">
      <button uiButton type="button" (click)="load()" data-test="tgt-refresh">{{ 'telegram.test.refresh' | transloco }}</button>
    </ui-page-header>
    @if (off()) { <ui-empty-state icon="info" [title]="'telegram.test.off' | transloco" data-test="tgt-off" /> }
    @else {
      <form class="form" (submit)="$event.preventDefault(); send()">
        <ui-form-field #c [label]="'telegram.test.chat' | transloco" [required]="true"><input [id]="c.controlId" type="text" maxlength="64" [value]="chat()" (input)="chat.set($any($event.target).value)" data-test="tgt-chat" /></ui-form-field>
        <ui-form-field #t [label]="'telegram.test.text' | transloco" [required]="true"><input [id]="t.controlId" type="text" maxlength="1000" autocomplete="off" [value]="text()" (input)="text.set($any($event.target).value)" data-test="tgt-text" /></ui-form-field>
        <button uiButton variant="primary" type="submit" [disabled]="busy() || !chat().trim() || !text().trim()" data-test="tgt-send">{{ 'telegram.test.send' | transloco }}</button>
      </form>
      <ul class="list">
        @for (m of messages(); track m.id) {
          <li [class.in]="m.inbound" data-test="tgt-message">
            <div class="meta">{{ m.inbound ? m.chatId : ('telegram.test.toChat' | transloco: { chat: m.chatId }) }} · {{ m.at | kyivDate: true }}</div>
            <div class="text">{{ m.text }}</div>
          </li>
        } @empty { <li class="none">{{ 'telegram.test.empty' | transloco }}</li> }
      </ul>
    }
  `,
  styles: `
    .form { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; margin: 14px 0; }
    .list { list-style: none; margin: 0; padding: 0; max-width: 720px; display: flex; flex-direction: column; gap: 8px; }
    .list li { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 10px 12px; }
    .list li.in { background: var(--ui-bg-2); }
    .list li.none { color: var(--ui-mute); }
    .meta { color: var(--ui-mute); font-size: 12px; }
    .text { white-space: pre-wrap; overflow-wrap: anywhere; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TelegramTest {
  private readonly api = inject(NotificationsService);
  protected readonly messages = signal<TelegramTestMessageDto[]>([]);
  protected readonly off = signal(false);
  protected readonly chat = signal('chat-1');
  protected readonly text = signal('');
  protected readonly busy = signal(false);

  constructor() { this.load(); }

  protected load(): void {
    this.api.listTelegramTestMessages({}, quiet()).subscribe({ next: (m) => { this.messages.set(m); this.off.set(false); }, error: () => this.off.set(true) });
  }

  protected send(): void {
    if (this.busy() || !this.chat().trim() || !this.text().trim()) return;
    this.busy.set(true);
    this.api.sendTelegramTestMessage({ body: { chatId: this.chat().trim(), text: this.text().trim() } }).subscribe({
      next: (m) => { this.busy.set(false); this.messages.set(m); this.text.set(''); },
      error: () => this.busy.set(false),
    });
  }
}
