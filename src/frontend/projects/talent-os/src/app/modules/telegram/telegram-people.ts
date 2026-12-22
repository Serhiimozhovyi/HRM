import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { NotificationsService, TelegramCodeDto, TelegramPersonDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDialog, UiEmptyState, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { SearchField } from '../../core/search-field';
import { deskCode, deskError } from '../veterans/veterans-desk';
import { quiet } from '../hr-control/control-common';

/**
 * «Telegram для працівників» (`notifications.telegram.manage`): людині без облікового запису видають одноразовий код на папірці. У списку лише
 * «підключено / ні». На папірці немає ПІБ: загублений папірець не каже, чий він. Код живе лише на екрані до виходу з папірця.
 */
@Component({
  selector: 'app-telegram-people',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiCell, UiDataTable, UiDialog, UiEmptyState, UiStatusBadge, SearchField],
  template: `
    @if (slip(); as s) {
      <div class="bar">
        <button uiButton type="button" (click)="closeSlip()" data-test="slip-back">{{ 'telegram.people.back' | transloco }}</button>
        <span class="grow">{{ 'telegram.people.slipFor' | transloco: { name: s.person.fullName } }}</span>
        <button uiButton variant="primary" type="button" (click)="print()" data-test="slip-print">{{ 'telegram.people.print' | transloco }}</button>
      </div>
      <article class="sheet" data-test="slip">
        <h1>{{ 'telegram.slip.title' | transloco }}</h1>
        <ol>
          <li>{{ (s.code.link ? 'telegram.slip.find' : 'telegram.slip.findNoName') | transloco: { bot: bot(s.code.link) } }}</li>
          <li>{{ 'telegram.slip.send' | transloco }}<p class="code">{{ s.code.code }}</p></li>
          <li>{{ 'telegram.slip.wait' | transloco }}</li>
        </ol>
        <p>{{ 'telegram.codeUntil' | transloco: { date: (s.code.expiresAt | kyivDate: true) } }}</p>
        <p class="small">{{ 'telegram.slip.consent' | transloco }}</p>
      </article>
    } @else {
      <ui-page-header [title]="'telegram.people.title' | transloco" [subtitle]="'telegram.people.subtitle' | transloco" />
      @if (failure(); as f) {
        <ui-empty-state [icon]="f === 'off' ? 'info' : 'alert'" [title]="(f === 'off' ? 'telegram.off' : 'telegram.failed') | transloco" [attr.data-test]="'tgp-' + f">
          @if (f !== 'off') { <button uiButton type="button" (click)="load()">{{ 'telegram.retry' | transloco }}</button> }
        </ui-empty-state>
      } @else {
        <div class="filters"><app-search-field [label]="'telegram.people.search' | transloco" [value]="query()" (searched)="find($event)" /></div>
        <p class="ui-mute">{{ (query().trim().length >= 3 ? 'telegram.people.found' : 'telegram.people.hint') | transloco }}</p>
        <ui-data-table [caption]="'telegram.people.title' | transloco" [columns]="columns" [rows]="rows()" rowKey="personId" [loading]="loading()"
                       [emptyTitle]="'telegram.people.empty' | transloco" [emptyDescription]="'telegram.people.emptyText' | transloco">
          <ng-template uiCell="fullName" let-p>{{ $any(p).fullName }}</ng-template>
          <ng-template uiCell="position" let-p>{{ $any(p).positionName || '—' }}<div class="mute">{{ $any(p).departmentName }}</div></ng-template>
          <ng-template uiCell="state" let-p>
            <ui-status-badge [tone]="$any(p).connected ? 'ok' : 'neutral'">{{ ($any(p).connected ? 'telegram.connected' : 'telegram.notConnected') | transloco }}</ui-status-badge>
            @if ($any(p).codeExpiresAt; as until) { <div class="mute">{{ 'telegram.people.codeActive' | transloco: { date: (until | kyivDate: true) } }}</div> }
          </ng-template>
          <ng-template uiCell="actions" let-p>
            @if ($any(p).hasAccount) { <span class="mute">{{ 'telegram.people.self' | transloco }}</span> }
            @else { <button uiButton size="sm" type="button" (click)="ask('issue', $any(p))" data-test="tgp-issue">{{ ($any(p).connected ? 'telegram.people.reissue' : 'telegram.people.issue') | transloco }}</button> }
            @if ($any(p).canDisconnect) { <button uiButton size="sm" variant="ghost" type="button" (click)="ask('disconnect', $any(p))" data-test="tgp-disconnect">{{ 'telegram.disconnect' | transloco }}</button> }
          </ng-template>
        </ui-data-table>
      }
    }
    @if (dialog(); as d) {
      <ui-dialog [title]="'telegram.people.' + d.kind + 'Title' | transloco" (closed)="dialog.set(null)">
        <p><strong>{{ d.person.fullName }}</strong></p>
        <p>{{ 'telegram.people.' + d.kind + 'Text' | transloco }}</p>
        @if (d.kind === 'issue') {
          <label class="check"><input type="checkbox" [checked]="consent()" (change)="consent.set($any($event.target).checked)" data-test="tgp-consent" /><span>{{ 'telegram.people.consent' | transloco }}</span></label>
        }
        @if (error()) { <p class="err" role="alert" data-test="tgp-error">{{ error() }}</p> }
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="dialog.set(null)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy() || (d.kind === 'issue' && !consent())" (click)="confirm()" data-test="tgp-confirm">{{ 'telegram.people.' + d.kind + 'Button' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: `
    .filters { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; margin: 14px 0 8px; }
    .mute { color: var(--ui-mute); font-size: 12px; }
    .check { display: flex; gap: 8px; align-items: flex-start; }
    .err { color: var(--ui-bad); }
    .bar { display: flex; gap: 12px; align-items: center; margin-bottom: 16px; }
    .grow { flex: 1; }
    .sheet { max-width: 480px; margin: 0 auto; padding: 24px; border: 1px solid var(--ui-line); background: var(--ui-bg); }
    .sheet h1 { font-size: 18px; margin: 0 0 12px; }
    .sheet li { margin-bottom: 8px; }
    .code { font: 600 30px var(--ui-mono); letter-spacing: 3px; margin: 8px 0; }
    .small { font-size: 12px; margin-top: 10px; }
    @media print {
      .bar { display: none; }
      .sheet { margin: 0; color: #000; background: #fff; }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TelegramPeople {
  private readonly api = inject(NotificationsService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly query = signal('');
  protected readonly rows = signal<TelegramPersonDto[]>([]);
  protected readonly loading = signal(true);
  protected readonly failure = signal<'' | 'off' | 'error'>('');
  protected readonly dialog = signal<{ kind: 'issue' | 'disconnect'; person: TelegramPersonDto } | null>(null);
  protected readonly consent = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly slip = signal<{ person: TelegramPersonDto; code: TelegramCodeDto } | null>(null);
  protected readonly columns: UiColumn[] = ['fullName', 'position', 'state', 'actions'].map((key) => ({ key, header: this.i18n.translate(`telegram.people.columns.${key}`) }));
  private seq = 0;

  constructor() { this.load(); }

  protected find(q: string): void { this.query.set(q); this.load(); }

  protected load(): void {
    const at = ++this.seq;
    this.loading.set(true);
    const q = this.query().trim();
    this.api.listTelegramPeople(q ? { q } : {}, quiet()).subscribe({
      next: (r) => { if (at !== this.seq) return; this.rows.set(r); this.failure.set(''); this.loading.set(false); },
      error: (e: unknown) => { if (at !== this.seq) return; this.failure.set(deskCode(e) === 'feature_disabled' ? 'off' : 'error'); this.loading.set(false); },
    });
  }

  protected ask(kind: 'issue' | 'disconnect', person: TelegramPersonDto): void { this.consent.set(false); this.error.set(''); this.dialog.set({ kind, person }); }

  protected confirm(): void {
    const d = this.dialog();
    if (!d || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const failed = (e: unknown) => { this.busy.set(false); this.error.set(deskError(this.i18n, e)); };
    if (d.kind === 'issue')
      this.api.issueTelegramCode({ personId: d.person.personId, body: { consent: true } }, quiet()).subscribe({
        next: (code) => { this.busy.set(false); this.dialog.set(null); this.slip.set({ person: d.person, code }); }, error: failed,
      });
    else
      this.api.disconnectTelegramPerson({ personId: d.person.personId }, quiet()).subscribe({
        next: () => { this.busy.set(false); this.dialog.set(null); this.toast.success(this.i18n.translate('telegram.disconnected')); this.load(); }, error: failed,
      });
  }

  protected closeSlip(): void { this.slip.set(null); this.load(); }
  protected bot(link: string | null): string { return link ? '@' + new URL(link).pathname.slice(1) : ''; }
  protected print(): void { window.print(); }
}
