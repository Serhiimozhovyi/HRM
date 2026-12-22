import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { NotificationsService, TelegramCodeDto, TelegramStatusDto } from 'api';
import { UiButton, UiEmptyState, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { TelegramFeatures } from './telegram-features';

/**
 * «Нагадування в Telegram» (`/me/telegram`): згода, одноразовий код, відключення будь-коли. Код є лише на екрані, поки сторінка відкрита;
 * id чату людина не бачить.
 */
@Component({
  selector: 'app-my-telegram',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, UiStatusBadge],
  template: `
    <ui-page-header [title]="'telegram.mine.title' | transloco" [subtitle]="'telegram.mine.subtitle' | transloco" />
    @if (failed()) {
      <ui-empty-state icon="alert" [title]="'telegram.failed' | transloco"><button uiButton type="button" (click)="load()" data-test="tg-retry">{{ 'telegram.retry' | transloco }}</button></ui-empty-state>
    }
    @if (status(); as s) {
      @if (s.connected) {
        <section class="card" data-test="tg-connected">
          <div class="row"><ui-status-badge tone="ok">{{ 'telegram.connected' | transloco }}</ui-status-badge><span class="ui-mute">{{ 'telegram.mine.since' | transloco: { date: (s.connectedAt | kyivDate) } }}</span></div>
          <p>{{ (s.enabled ? 'telegram.mine.connectedText' : 'telegram.mine.pausedText') | transloco }}</p>
          <div class="row"><button uiButton type="button" [disabled]="busy()" (click)="disconnect()" data-test="tg-disconnect">{{ 'telegram.disconnect' | transloco }}</button></div>
        </section>
      } @else if (!s.enabled) {
        <ui-empty-state icon="info" [title]="'telegram.off' | transloco" [description]="'telegram.mine.offText' | transloco" data-test="tg-off" />
      } @else {
        <section class="card">
          <h2>{{ 'telegram.what.title' | transloco }}</h2>
          <ul>@for (k of what; track k) { <li>{{ 'telegram.what.' + k | transloco }}</li> }</ul>
          <p class="ui-mute">{{ 'telegram.what.never' | transloco }}</p>
          <label class="check"><input type="checkbox" [checked]="consent()" (change)="consent.set($any($event.target).checked)" data-test="tg-consent" /><span>{{ 'telegram.consent' | transloco }}</span></label>
          <div class="row"><button uiButton variant="primary" type="button" [disabled]="!consent() || busy()" (click)="issue()" data-test="tg-issue">{{ (code() ? 'telegram.mine.newCode' : 'telegram.mine.getCode') | transloco }}</button></div>
        </section>
        @if (code(); as c) {
          <section class="card" role="status" data-test="tg-code">
            <h2>{{ 'telegram.mine.codeTitle' | transloco }}</h2>
            <p class="code">{{ c.code }}</p>
            <p>{{ (c.link ? 'telegram.mine.codeLink' : 'telegram.mine.codeText') | transloco }} {{ 'telegram.codeUntil' | transloco: { date: (c.expiresAt | kyivDate: true) } }}</p>
            <div class="row">
              @if (safe(c.link); as url) { <a uiButton variant="primary" [href]="url" target="_blank" rel="noopener noreferrer" data-test="tg-open">{{ 'telegram.mine.open' | transloco }}</a> }
              <button uiButton type="button" [disabled]="busy()" (click)="load()" data-test="tg-check">{{ 'telegram.mine.check' | transloco }}</button>
            </div>
          </section>
        }
      }
    }
  `,
  styles: `
    :host { display: block; max-width: 720px; }
    .card { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 16px; margin: 14px 0; }
    .card h2 { font-size: 14px; margin: 0 0 8px; }
    .card p { margin: 8px 0; }
    .card ul { margin: 0; padding-left: 20px; }
    .row { display: flex; flex-wrap: wrap; gap: 10px; align-items: center; }
    .check { display: flex; gap: 8px; align-items: flex-start; margin: 12px 0; }
    .code { font: 600 28px var(--ui-mono); letter-spacing: 2px; user-select: all; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyTelegram {
  private readonly api = inject(NotificationsService);
  private readonly features = inject(TelegramFeatures);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly what = ['learning', 'event', 'plan'];
  protected readonly status = signal<TelegramStatusDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly consent = signal(false);
  protected readonly code = signal<TelegramCodeDto | null>(null);
  protected readonly busy = signal(false);

  constructor() { this.load(); }

  protected load(): void {
    const waiting = this.code() !== null;
    this.busy.set(true);
    this.api.getMyTelegram().subscribe({
      next: (s) => {
        this.busy.set(false);
        this.failed.set(false);
        this.status.set(s);
        this.features.connected(s.connected);
        if (s.connected) this.code.set(null);
        else if (waiting) this.toast.error(this.i18n.translate('telegram.mine.notYet'));
      },
      error: () => { this.busy.set(false); this.failed.set(this.status() === null); },
    });
  }

  protected issue(): void {
    if (!this.consent() || this.busy()) return;
    this.busy.set(true);
    this.api.issueMyTelegramCode({ body: { consent: true } }).subscribe({
      next: (c) => { this.busy.set(false); this.code.set(c); },
      error: () => this.busy.set(false),
    });
  }

  protected disconnect(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.disconnectMyTelegram().subscribe({
      next: () => { this.consent.set(false); this.toast.success(this.i18n.translate('telegram.disconnected')); this.load(); },
      error: () => this.busy.set(false),
    });
  }

  protected safe(link: string | null): string | null { return link?.startsWith('https://t.me/') ? link : null; }
}
