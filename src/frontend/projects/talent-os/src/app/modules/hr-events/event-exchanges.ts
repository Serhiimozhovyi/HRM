import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, effect, inject, input, output, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrEventCardDto, HrEventExchangeDto, HrEventsService } from 'api';
import { UiButton, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ManagerInbox } from '../manager/manager-common';
import { EVENT_STYLES, EXCHANGE_TONE, errorText, fileNameFrom, isClosed, isExchangeStep, problemCode, quiet, readProblem } from './hr-events-common';

/**
 * Вкладка «Обміни» (лише `hradmin.hr-event.handle`, батьківська панель її й не показує без права): підготовка пакета для 1С чи DocNet,
 * повтор обміну за `actions.canRetry`, журнал обмінів. У журналі — лише коди, система й статус, без реквізитів наказу.
 * Сум тут немає: оклад у файлі пакета додає сервер за правом `.pay`.
 */
@Component({
  selector: 'app-event-exchanges',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiStatusBadge],
  template: `
    <section class="stack" data-test="exchanges">
      @if (system(); as sys) {
        <fieldset data-test="package-block">
          <legend>{{ 'hrEvents.exchanges.packageTitle' | transloco: { system: ('hrEvents.system.' + sys | transloco) } }}</legend>
          <p class="small">{{ 'hrEvents.exchanges.manualHint' | transloco: { system: ('hrEvents.system.' + sys | transloco) } }}</p>
          <fieldset class="fmt">
            <legend class="small">{{ 'hrEvents.exchanges.format' | transloco }}</legend>
            <label><input type="radio" name="fmt" value="xlsx" [checked]="format() === 'xlsx'" (change)="format.set('xlsx')" data-test="format-xlsx" /> XLSX</label>
            <label><input type="radio" name="fmt" value="json" [checked]="format() === 'json'" (change)="format.set('json')" data-test="format-json" /> JSON</label>
          </fieldset>
          @if (exportError()) { <p class="err" id="export-error" role="alert" data-test="export-error">{{ exportError() }}</p> }
          @if (exported()) { <div class="notice ok" role="status" tabindex="-1" data-focus="export-ok" data-test="export-ok">{{ 'hrEvents.exchanges.exported' | transloco: { name: exported() } }}</div> }
          <div><button uiButton variant="primary" type="button" [disabled]="busy()" (click)="exportPackage(sys)" data-test="export" [attr.aria-describedby]="exportError() ? 'export-error' : null">
            {{ 'hrEvents.exchanges.export' | transloco: { system: ('hrEvents.system.' + sys | transloco) } }}</button></div>
        </fieldset>
      } @else {
        <div class="notice" data-test="no-exchange">{{ (closed() ? 'hrEvents.exchanges.closed' : 'hrEvents.exchanges.notExchange') | transloco }}</div>
      }

      @if (card().actions.canRetry) {
        @if (retrying()) {
          <fieldset data-test="retry-form">
            <legend>{{ 'hrEvents.retry.title' | transloco }}</legend>
            <p class="small">{{ 'hrEvents.retry.text' | transloco }}</p>
            @if (retryError()) { <p class="err" id="retry-error" role="alert" data-test="retry-error">{{ retryError() }}</p> }
            <div class="row">
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="retry()" data-test="retry-confirm" [attr.aria-describedby]="retryError() ? 'retry-error' : null">{{ 'hrEvents.retry.confirm' | transloco }}</button>
              <button uiButton variant="ghost" type="button" (click)="retrying.set(false)" data-test="retry-cancel">{{ 'app.cancel' | transloco }}</button>
            </div>
          </fieldset>
        } @else {
          <div class="notice bad" data-test="exchange-failed">{{ 'hrEvents.retry.failed' | transloco }}
            <button uiButton size="sm" type="button" (click)="startRetry()" data-test="retry">{{ 'hrEvents.retry.action' | transloco }}</button></div>
        }
      } @else if (waiting()) {
        <div class="notice" data-test="exchange-waiting">{{ 'hrEvents.exchanges.waiting' | transloco }}</div>
      }

      <h3>{{ 'hrEvents.exchanges.journal' | transloco }}</h3>
      @if (state() === 'loading') {
        <p class="mute" aria-live="polite">{{ 'app.loading' | transloco }}</p>
      } @else if (state() === 'error') {
        <div class="notice bad" data-test="journal-error">{{ journalError() }}
          <button uiButton size="sm" type="button" (click)="loadJournal()" data-test="journal-retry">{{ 'hrEvents.again' | transloco }}</button></div>
      } @else if (rows().length === 0) {
        <p class="mute" data-test="journal-empty">{{ 'hrEvents.exchanges.empty' | transloco }}</p>
      } @else {
        <div class="tw" tabindex="0" role="region" [attr.aria-label]="'hrEvents.exchanges.journal' | transloco">
          <table class="t" data-test="journal">
            <thead><tr>
              <th scope="col">{{ 'hrEvents.exchanges.columns.at' | transloco }}</th><th scope="col">{{ 'hrEvents.exchanges.columns.system' | transloco }}</th>
              <th scope="col">{{ 'hrEvents.exchanges.columns.operation' | transloco }}</th><th scope="col">{{ 'hrEvents.exchanges.columns.status' | transloco }}</th>
              <th scope="col">{{ 'hrEvents.exchanges.columns.code' | transloco }}</th>
            </tr></thead>
            <tbody>
              @for (x of rows(); track x.id) {
                <tr data-test="exchange-row">
                  <td>{{ x.at | kyivDate: true }}</td><td>{{ 'hrEvents.system.' + x.system | transloco }}</td><td>{{ 'hrEvents.operation.' + x.operation | transloco }}</td>
                  <td><ui-status-badge [tone]="tone(x.status)">{{ 'hrEvents.exchangeStatus.' + x.status | transloco }}</ui-status-badge></td>
                  <td class="mono">{{ x.errorCode || x.externalRef || '—' }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <p class="small mute">{{ 'hrEvents.exchanges.codesOnly' | transloco }}</p>
      }
    </section>
  `,
  styles: [EVENT_STYLES, `.fmt { flex-direction: row; gap: 16px; border: 0; padding: 0; } .fmt label { font-size: 13px; display: inline-flex; gap: 4px; align-items: center; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventExchanges {
  readonly card = input.required<HrEventCardDto>();
  readonly cardChange = output<{ card: HrEventCardDto; message: string }>();

  private readonly api = inject(HrEventsService);
  private readonly i18n = inject(TranslocoService);
  private readonly inbox = inject(ManagerInbox);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  protected readonly rows = signal<HrEventExchangeDto[]>([]);
  protected readonly state = signal<'loading' | 'ready' | 'error'>('loading');
  protected readonly journalError = signal('');
  protected readonly format = signal<'xlsx' | 'json'>('xlsx');
  protected readonly busy = signal(false);
  protected readonly exportError = signal('');
  protected readonly exported = signal('');
  protected readonly retrying = signal(false);
  protected readonly retryError = signal('');

  constructor() {
    effect(() => { const id = this.card().event.id; untracked(() => this.loadJournal(id)); });
  }

  protected system(): 'onec' | 'docnet' | null {
    const c = this.card();
    return !isClosed(c.event.status) && isExchangeStep(c.event.currentStep) ? c.event.currentStep : null;
  }
  protected closed(): boolean { return isClosed(this.card().event.status); }
  protected waiting(): boolean {
    const c = this.card();
    return c.steps.find((s) => s.code === c.event.currentStep)?.status === 'waiting_adapter';
  }
  protected tone = (s: string) => EXCHANGE_TONE[s] ?? 'neutral';

  protected loadJournal(id: string = this.card().event.id): void {
    this.state.set('loading');
    this.api.listHrEventExchanges({ id }, quiet()).subscribe({
      next: (r) => { this.rows.set(r); this.state.set('ready'); },
      error: (e) => { this.journalError.set(errorText(e, this.i18n)); this.state.set('error'); },
    });
  }

  protected exportPackage(system: 'onec' | 'docnet'): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.exportError.set('');
    this.exported.set('');
    const format = this.format();
    this.api.exportHrEventPackage$Response({ id: this.card().event.id, system, format }, quiet()).subscribe({
      next: (resp) => {
        this.busy.set(false);
        const name = fileNameFrom(resp.headers.get('Content-Disposition'), `hr-events-${system}.${format}`);
        this.download(resp.body as unknown as Blob, name);
        this.exported.set(name);
        this.focusSoon('[data-focus="export-ok"]');
        this.loadJournal();
      },
      error: async (e) => {
        this.busy.set(false);
        const p = await readProblem(e);
        this.exportError.set(errorText(p, this.i18n));
        this.focusSoon('#export-error');
      },
    });
  }

  private download(blob: Blob, name: string): void {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = name;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 0);
  }

  protected startRetry(): void { this.retryError.set(''); this.retrying.set(true); this.focusSoon('[data-test="retry-confirm"]'); }

  protected retry(): void {
    const c = this.card();
    if (this.busy() || !c.event.currentStep) return;
    this.busy.set(true);
    this.retryError.set('');
    this.api.retryHrEventStep({ id: c.event.id, code: c.event.currentStep, body: { version: c.version } }, quiet()).subscribe({
      next: (next) => {
        this.busy.set(false);
        this.retrying.set(false);
        void this.inbox.refresh();
        this.cardChange.emit({ card: next, message: 'hrEvents.result.retried' });
      },
      error: (e) => {
        this.busy.set(false);
        this.retryError.set(problemCode(e) === 'version_conflict' ? this.i18n.translate('hrEvents.errors.version_conflict') : errorText(e, this.i18n));
        this.focusSoon('#retry-error');
      },
    });
  }

  private focusSoon(selector: string): void {
    afterNextRender(() => (this.host.nativeElement.querySelector(selector) as HTMLElement | null)?.focus(), { injector: this.injector });
  }
}
