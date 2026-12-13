import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, inject, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrEventBatchItemResultDto, HrEventItemDto, HrEventsService } from 'api';
import { firstValueFrom } from 'rxjs';
import { UiButton, UiDrawer, UiFormField } from 'ui';
import { ManagerInbox } from '../manager/manager-common';
import { EVENT_STYLES, errorText, fileNameFrom, kyivToday, newKey, quiet, readProblem } from './hr-events-common';

type Code = 'onec' | 'docnet';
interface RowResult { status: 'ok' | 'error'; code: string | null }

/**
 * Пакетне закриття (`/hr-events/batch`, лише `.handle`): «Наказ у 1С» чи «Підписання в DocNet» для кількох подій. Кожен елемент — окрема
 * транзакція на сервері, результат показуємо по кожному рядку; «Повторити невдалі» чіпає лише їх. Версію беремо з рядка списку на
 * момент показу (`version` у `HrEventItemDto`): вона відповідає тому, що бачив кадровик, а застарілу сервер відхилить `version_conflict` по
 * рядку; після відповіді список перечитується, щоб «Повторити невдалі» мало свіжі версії. Один `Idempotency-Key` на спробу: повтор тієї
 * самої спроби (збій мережі) йде з тим самим ключем, «Повторити невдалі» — з новим. Рядки за замовчуванням не вибрані («Вибрати всі»). Також — експорт пакета на систему.
 */
@Component({
  selector: 'app-event-batch',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField],
  template: `
    <ui-drawer [title]="'hrEvents.batch.title' | transloco" [subtitle]="'hrEvents.batch.subtitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()" data-test="batch-panel">
      @if (summary(); as s) {
        <div class="notice" [class.warn]="s.failed > 0" [class.ok]="s.failed === 0" role="status" tabindex="-1" data-focus="summary" data-test="batch-summary">
          <b>{{ (s.failed ? 'hrEvents.batch.summaryFailed' : 'hrEvents.batch.summaryOk') | transloco: { ok: s.ok, failed: s.failed } }}</b>
          @if (s.failed) {
            {{ 'hrEvents.batch.retryHint' | transloco }}
            <button uiButton size="sm" type="button" [disabled]="busy()" (click)="run(true)" data-test="batch-retry">{{ 'hrEvents.batch.retry' | transloco }}</button>
          }
        </div>
      }
      <p class="small">{{ 'hrEvents.batch.hint' | transloco }}</p>
      <div class="row">
        <ui-form-field #c [label]="'hrEvents.batch.step' | transloco">
          <select [id]="c.controlId" [disabled]="busy() || !!results()" (change)="setCode($any($event.target).value)" data-test="batch-code">
            <option value="onec" [selected]="code() === 'onec'">{{ 'hrEvents.system.onec' | transloco }}</option>
            <option value="docnet" [selected]="code() === 'docnet'">{{ 'hrEvents.system.docnet' | transloco }}</option>
          </select>
        </ui-form-field>
        @if (code() === 'onec') {
          <ui-form-field #d [label]="'hrEvents.batch.date' | transloco" [required]="true" [error]="dateError() ? ('hrEvents.errors.reference_date_required' | transloco) : ''">
            <input [id]="d.controlId" type="date" [value]="date()" [disabled]="!!results()" (input)="date.set($any($event.target).value); dateError.set(false)"
                   [attr.aria-invalid]="dateError() ? 'true' : null" [attr.aria-describedby]="dateError() ? d.controlId + '-error' : null" data-test="batch-date" />
          </ui-form-field>
        }
      </div>

      @if (state() === 'loading') {
        <p class="mute" aria-live="polite">{{ 'app.loading' | transloco }}</p>
      } @else if (state() === 'error') {
        <div class="notice bad" data-test="batch-load-error">{{ loadError() }}<button uiButton size="sm" type="button" (click)="load()" data-test="batch-reload">{{ 'hrEvents.again' | transloco }}</button></div>
      } @else if (rows().length === 0) {
        <p class="mute" data-test="batch-empty">{{ 'hrEvents.batch.empty' | transloco }}</p>
      } @else {
        @if (truncated()) { <p class="small" data-test="batch-truncated">{{ 'hrEvents.batch.truncated' | transloco: { count: rows().length } }}</p> }
        @if (!results()) {
          <div><button uiButton size="sm" type="button" [disabled]="busy()" (click)="toggleAll()" data-test="batch-select-all">
            {{ (allSelected() ? 'hrEvents.batch.clearAll' : 'hrEvents.batch.selectAll') | transloco }}</button></div>
        }
        <div class="tw" tabindex="0" role="region" [attr.aria-label]="'hrEvents.batch.title' | transloco">
          <table class="t" data-test="batch-table">
            <thead><tr>
              <th scope="col"><span class="ui-sr-only">{{ 'hrEvents.batch.select' | transloco }}</span></th>
              <th scope="col">{{ 'hrEvents.batch.columns.event' | transloco }}</th><th scope="col">{{ 'hrEvents.batch.columns.department' | transloco }}</th>
              <th scope="col">{{ 'hrEvents.batch.columns.reference' | transloco }}</th><th scope="col">{{ 'hrEvents.batch.columns.note' | transloco }}</th>
              <th scope="col">{{ 'hrEvents.batch.columns.result' | transloco }}</th>
            </tr></thead>
            <tbody>
              @for (r of rows(); track r.id) {
                <tr data-test="batch-row" [attr.data-id]="r.id">
                  <td><input type="checkbox" [checked]="selected()[r.id] === true" [disabled]="isDone(r.id) || busy()" (change)="toggle(r.id, $any($event.target).checked)"
                             [attr.aria-label]="'hrEvents.batch.selectRow' | transloco: { number: r.number }" data-test="batch-select" /></td>
                  <td class="mono">{{ r.number }}</td>
                  <td>{{ r.departmentName }}</td>
                  <td><input type="text" maxlength="64" [value]="refs()[r.id] ?? ''" [disabled]="isDone(r.id)" (input)="setRef(r.id, $any($event.target).value)"
                             [attr.aria-label]="('hrEvents.batch.referenceFor.' + code()) | transloco: { number: r.number }" [attr.aria-invalid]="badField(r.id) === 'reference' ? 'true' : null"
                             [attr.aria-describedby]="badField(r.id) ? 'br-' + r.id : null" class="w-ref" data-test="batch-ref" /></td>
                  <td><input type="text" maxlength="500" [value]="notes()[r.id] ?? ''" [disabled]="isDone(r.id)" (input)="setNote(r.id, $any($event.target).value)"
                             [attr.aria-label]="'hrEvents.batch.noteFor' | transloco: { number: r.number }" [attr.aria-invalid]="badField(r.id) === 'note' ? 'true' : null"
                             [attr.aria-describedby]="badField(r.id) ? 'br-' + r.id : null" class="w-note" data-test="batch-note" /></td>
                  <td [id]="'br-' + r.id" data-test="batch-result">
                    @if (results()?.[r.id]; as x) { {{ x.status === 'ok' ? ('hrEvents.batch.rowOk' | transloco) : ('hrEvents.batch.rowFailed' | transloco: { reason: reason(x.code) }) }} } @else { — }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        @if (error()) { <p class="err" id="batch-error" role="alert" data-test="batch-error">{{ error() }}</p> }
        <div class="row">
          @if (!results()) {
            <button uiButton variant="primary" type="button" [disabled]="busy() || selectedIds().length === 0" (click)="run(false)" data-test="batch-run" [attr.aria-describedby]="error() ? 'batch-error' : null">
              {{ 'hrEvents.batch.run' | transloco: { count: selectedIds().length } }}</button>
          } @else if (summary()?.failed === 0) {
            <button uiButton type="button" (click)="reset()" data-test="batch-new">{{ 'hrEvents.batch.newSelection' | transloco }}</button>
          }
          <button uiButton type="button" [disabled]="busy()" (click)="exportAll()" data-test="batch-export">{{ 'hrEvents.batch.export' | transloco: { system: ('hrEvents.system.' + code() | transloco) } }}</button>
        </div>
        @if (exportMessage()) { <p class="small" role="status" data-test="batch-export-result">{{ exportMessage() }}</p> }
        @if (exportError()) { <p class="err" role="alert" data-test="batch-export-error">{{ exportError() }}</p> }
      }
    </ui-drawer>
  `,
  styles: [EVENT_STYLES, `.w-ref { width: 110px; } .w-note { width: 170px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventBatch {
  /** Хоча б один рядок закрито: журнал перечитує плитки й таблицю. */
  readonly changed = output<void>();
  readonly closed = output<void>();

  private readonly api = inject(HrEventsService);
  private readonly i18n = inject(TranslocoService);
  private readonly inbox = inject(ManagerInbox);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  protected readonly code = signal<Code>('onec');
  protected readonly date = signal(kyivToday());
  protected readonly dateError = signal(false);
  protected readonly rows = signal<HrEventItemDto[]>([]);
  protected readonly state = signal<'loading' | 'ready' | 'error'>('loading');
  protected readonly loadError = signal('');
  protected readonly selected = signal<Record<string, boolean>>({});
  protected readonly truncated = signal(false);
  protected readonly refs = signal<Record<string, string>>({});
  protected readonly notes = signal<Record<string, string>>({});
  protected readonly results = signal<Record<string, RowResult> | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly exportMessage = signal('');
  protected readonly exportError = signal('');
  protected readonly selectedIds = computed(() => this.rows().filter((r) => this.selected()[r.id] === true && !this.isDone(r.id)).map((r) => r.id));
  protected readonly allSelected = computed(() => { const open = this.rows().filter((r) => !this.isDone(r.id)); return open.length > 0 && open.every((r) => this.selected()[r.id] === true); });
  protected readonly summary = computed(() => {
    const res = this.results();
    if (!res) return null;
    const all = Object.values(res);
    return { ok: all.filter((x) => x.status === 'ok').length, failed: all.filter((x) => x.status === 'error').length };
  });

  /** Ключ ідемпотентності поточної спроби й відбиток її тіла: той самий ключ — лише для тієї самої відправки. */
  private attempt: { key: string; fingerprint: string } | null = null;

  constructor() { this.load(); }

  protected load(): void {
    this.state.set('loading');
    this.api.listHrEvents({ step: this.code(), status: 'live', limit: 100 }, quiet()).subscribe({
      next: (p) => {
        const rows = p.items.filter((e) => e.currentStep === this.code());
        this.rows.set(rows);
        this.truncated.set(!!p.nextCursor);
        this.state.set('ready');
      },
      error: (e) => { this.loadError.set(errorText(e, this.i18n)); this.state.set('error'); },
    });
  }

  /**
   * Тихе перечитування списку після пакета: нові версії для невдалих рядків. Закриті рядки, яких уже немає в списку, лишаються з результатом;
   * збій перечитування нічого не ламає (рядки зі старими версіями дадуть `version_conflict`).
   */
  private async refreshRows(): Promise<void> {
    const code = this.code();
    try {
      const p = await firstValueFrom(this.api.listHrEvents({ step: code, status: 'live', limit: 100 }, quiet()));
      if (code !== this.code()) return;
      const fresh = p.items.filter((e) => e.currentStep === code);
      const byId = new Map(fresh.map((r) => [r.id, r]));
      const old = this.rows();
      const oldIds = new Set(old.map((r) => r.id));
      // Порядок збережено: оновлений рядок на місці, закритий (його вже немає в списку) лишається з результатом.
      this.rows.set([...old.flatMap((r) => byId.get(r.id) ?? (this.results()?.[r.id] != null ? [r] : [])), ...fresh.filter((r) => !oldIds.has(r.id))]);
      this.truncated.set(!!p.nextCursor);
    } catch { /* лишаємо показані рядки */ }
  }

  protected toggleAll(): void {
    const on = !this.allSelected();
    this.selected.set(Object.fromEntries(this.rows().filter((r) => !this.isDone(r.id)).map((r) => [r.id, on])));
  }

  protected setCode(c: string): void { this.code.set(c === 'docnet' ? 'docnet' : 'onec'); this.reset(); }
  protected reset(): void { this.results.set(null); this.selected.set({}); this.attempt = null; this.refs.set({}); this.notes.set({}); this.error.set(''); this.load(); }
  protected toggle(id: string, on: boolean): void { this.selected.update((s) => ({ ...s, [id]: on })); }
  protected setRef(id: string, v: string): void { this.refs.update((s) => ({ ...s, [id]: v })); this.clearBad(id); }
  protected setNote(id: string, v: string): void { this.notes.update((s) => ({ ...s, [id]: v })); this.clearBad(id); }
  protected isDone(id: string): boolean { return this.results()?.[id]?.status === 'ok'; }

  protected badField(id: string): 'reference' | 'note' | null {
    const x = this.results()?.[id];
    if (!x || x.status !== 'error') return null;
    return x.code === 'note_required' ? 'note' : x.code === 'reference_required' || x.code === 'validation' ? 'reference' : null;
  }

  private clearBad(id: string): void {
    const r = this.results();
    if (r?.[id]?.status === 'error') this.results.set({ ...r, [id]: { status: 'error', code: null } });
  }

  protected reason(code: string | null): string {
    if (!code) return this.i18n.translate('hrEvents.errors.generic');
    const key = `hrEvents.errors.${code}`;
    const t = this.i18n.translate(key);
    return t === key ? code : t;
  }

  /** `retryOnly` — лише рядки з помилкою; закриті не змінюються. */
  protected run(retryOnly: boolean): void {
    if (this.busy()) return;
    const prev = this.results() ?? {};
    const ids = retryOnly ? Object.keys(prev).filter((id) => prev[id].status === 'error') : this.selectedIds();
    if (!ids.length) return;
    if (this.code() === 'onec' && !this.date()) { this.dateError.set(true); this.focusSoon('[aria-invalid="true"]'); return; }
    this.busy.set(true);
    this.error.set('');
    const byId = new Map(this.rows().map((r) => [r.id, r]));
    const missing: Record<string, RowResult> = {};
    const items = ids.flatMap((id) => {
      const row = byId.get(id);
      if (!row) missing[id] = { status: 'error', code: 'hr_event_not_found' };
      return row ? [{ id, version: row.version, reference: (this.refs()[id] ?? '').trim() || null, referenceDate: this.code() === 'onec' ? this.date() : null, note: (this.notes()[id] ?? '').trim() || null }] : [];
    });
    if (!items.length) { this.finish(prev, missing); return; }
    const body = { code: this.code(), items };
    const fingerprint = JSON.stringify(body);
    if (this.attempt?.fingerprint !== fingerprint) this.attempt = { key: newKey(), fingerprint };
    this.api.completeHrEventSteps({ 'Idempotency-Key': this.attempt.key, body }, quiet()).subscribe({
      next: (res) => {
        this.attempt = null;
        const merged: Record<string, RowResult> = { ...missing };
        for (const r of res.items as HrEventBatchItemResultDto[]) if (r.id) merged[r.id] = { status: r.status === 'ok' ? 'ok' : 'error', code: r.code ?? null };
        this.finish(prev, merged);
      },
      error: (e) => {
        this.busy.set(false);
        this.error.set(errorText(e, this.i18n));
        this.focusSoon('#batch-error');
      },
    });
  }

  private finish(prev: Record<string, RowResult>, now: Record<string, RowResult>): void {
    this.results.set({ ...prev, ...now });
    this.changed.emit();
    void this.inbox.refresh();
    void this.refreshRows().finally(() => {
      this.busy.set(false);
      this.focusSoon('[data-focus="summary"]');
    });
  }

  protected async exportAll(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.exportMessage.set('');
    this.exportError.set('');
    try {
      const resp = await firstValueFrom(this.api.exportHrEventPackages$Response({ system: this.code(), format: 'xlsx' }, quiet()));
      const name = fileNameFrom(resp.headers.get('Content-Disposition'), `hr-events-${this.code()}.xlsx`);
      const url = URL.createObjectURL(resp.body as unknown as Blob);
      const a = document.createElement('a');
      a.href = url; a.download = name; a.click();
      setTimeout(() => URL.revokeObjectURL(url), 0);
      const total = resp.headers.get('X-Total-Count');
      this.exportMessage.set(this.i18n.translate('hrEvents.batch.exported', { name, total: total ?? '' }));
    } catch (e) {
      const p = await readProblem(e);
      this.exportError.set(errorText(p, this.i18n));
    } finally {
      this.busy.set(false);
    }
  }

  private focusSoon(selector: string): void {
    afterNextRender(() => (this.host.nativeElement.querySelector(selector) as HTMLElement | null)?.focus(), { injector: this.injector });
  }
}
