import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CompensationService, RewardPreviewDto, RewardRowDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiTabs, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ListMemory, listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { SearchField } from '../../core/search-field';
import { num, quiet } from '../hr-control/control-common';
import { RewardFigures } from './reward-figures';
import { RewardImport } from './reward-import';

const KEY = 'rewards';

/** C&B переглядає «Вашу загальну винагороду» працівників за рік і надсилає її (`comp.salary.read`). */
@Component({
  selector: 'app-rewards-page',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiCell, UiDataTable, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiTabs, SearchField, RewardFigures, RewardImport],
  template: `
    <ui-page-header [title]="'rewards.title' | transloco" [subtitle]="'rewards.subtitle' | transloco" />
    @if (failure(); as f) {
      <ui-empty-state [icon]="f === 'off' ? 'info' : 'alert'" [title]="(f === 'off' ? 'rewards.off' : 'rewards.failed') | transloco" [attr.data-test]="'rewards-' + f">
        @if (f !== 'off') { <button uiButton type="button" (click)="load(true)">{{ 'rewards.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      <ui-tabs [tabs]="tabs" [selected]="tab()" idPrefix="rewards" (selectedChange)="pickTab($event)" />
      <div role="tabpanel" [id]="'rewards-panel-' + tab()" [attr.aria-labelledby]="'rewards-tab-' + tab()">
      @if (tab() === 'import') { <app-reward-import class="import" /> } @else {
      <div class="filters">
        <ui-form-field #y [label]="'rewards.year' | transloco">
          <select [id]="y.controlId" (change)="filter({ year: $any($event.target).value })" data-test="rewards-year">
            @for (o of years; track o) { <option [value]="o" [selected]="o === year()">{{ o }}</option> }
          </select>
        </ui-form-field>
        @if (!query()) {
          <ui-form-field #s [label]="'rewards.state.label' | transloco">
            <select [id]="s.controlId" (change)="filter({ state: $any($event.target).value })" data-test="rewards-state">
              @for (o of ['', 'unsent', 'sent']; track o) { <option [value]="o" [selected]="o === ls.v('state')">{{ 'rewards.state.' + (o || 'all') | transloco }}</option> }
            </select>
          </ui-form-field>
        }
        <app-search-field [label]="'rewards.search' | transloco" [value]="query()" (searched)="find($event)" />
        <button uiButton variant="primary" type="button" [disabled]="!picked().size" (click)="confirming.set([...picked()])" data-test="rewards-send">{{ 'rewards.send' | transloco: { n: picked().size } }}</button>
        <button uiButton type="button" [disabled]="!rows().length" (click)="pickAll()" data-test="rewards-all">{{ (allPicked() ? 'rewards.pickNone' : 'rewards.pickAll') | transloco }}</button>
      </div>
      <ui-data-table [caption]="'rewards.title' | transloco" [columns]="columns" [rows]="rows()" rowKey="employmentId" [loading]="loading()" [hasMore]="!!cursor()" (loadMore)="load(false)"
                     [emptyTitle]="'rewards.empty' | transloco" [emptyDescription]="'rewards.emptyText' | transloco">
        <ng-template uiCell="pick" let-r><input type="checkbox" [checked]="picked().has($any(r).employmentId)" (change)="toggle($any(r).employmentId)"
          [attr.aria-label]="'rewards.pick' | transloco: { name: $any(r).fullName }" data-test="rewards-pick" /></ng-template>
        <ng-template uiCell="fullName" let-r><button type="button" class="link" (click)="open($any(r))" data-test="rewards-open">{{ $any(r).fullName }}</button></ng-template>
        <ng-template uiCell="sentAt" let-r>{{ $any(r).sentAt ? ($any(r).sentAt | kyivDate) : ('rewards.notSent' | transloco) }}</ng-template>
        <ng-template uiCell="openedAt" let-r>{{ $any(r).openedAt ? ($any(r).openedAt | kyivDate) : '—' }}</ng-template>
      </ui-data-table>
      }
      </div>
    }
    @if (shown(); as r) {
      <ui-drawer [title]="r.fullName" [subtitle]="r.positionName + ' · ' + r.departmentName" (closed)="shown.set(null)">
        @if (preview(); as p) {
          <p class="mute">{{ 'rewards.preview.hint' | transloco: { year: p.year } }}</p>
          <app-reward-figures [figures]="p.current" />
          @if (changed()) { <p data-test="rewards-changed">{{ 'rewards.preview.changed' | transloco }}</p> }
        } @else if (previewFailed()) {
          <p role="alert">{{ 'rewards.failed' | transloco }}</p>
          <button uiButton type="button" (click)="open(r)">{{ 'rewards.retry' | transloco }}</button>
        } @else { <p class="mute" role="status">{{ 'rewards.loading' | transloco }}</p> }
        @if (preview(); as p) {
          <div uiDrawerActions>
            @if (num(p.current.months) > 0) {
              <button uiButton variant="primary" type="button" (click)="confirming.set([r.employmentId])" data-test="rewards-send-one">{{ (p.sent ? 'rewards.sendAgain' : 'rewards.sendOne') | transloco }}</button>
            } @else { <span class="mute">{{ 'rewards.preview.noSalary' | transloco }}</span> }
          </div>
        }
      </ui-drawer>
    }
    @if (confirming(); as ids) {
      <ui-dialog [title]="'rewards.confirm.title' | transloco: { n: ids.length }" [closeLabel]="'app.close' | transloco" (closed)="closeConfirm()">
        <p>{{ 'rewards.confirm.text' | transloco: { year: year() } }}</p>
        <ng-container uiDialogActions>
          <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="closeConfirm()">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="send(ids)" data-test="rewards-confirm">{{ 'rewards.sendOne' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: `
    .filters { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; margin: 14px 0 12px; }
    .import { display: block; padding-top: 14px; }
    .link { background: none; border: 0; padding: 0; color: var(--ui-accent); cursor: pointer; font: inherit; text-align: left; }
    .mute { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RewardsPage {
  private readonly api = inject(CompensationService);
  private readonly i18n = inject(TranslocoService);
  private readonly toast = inject(UiToastService);
  private readonly memory = inject(ListMemory);
  protected readonly ls = listState(KEY);
  protected readonly num = num;

  /** Торік — типовий рік: нинішній ще не завершено (крім грудня). */
  private readonly now = new Date();
  protected readonly years = [0, 1, 2, 3].map((n) => String(this.now.getFullYear() - n));
  protected readonly year = computed(() => (this.years.includes(this.ls.v('year')) ? this.ls.v('year') : this.years[this.now.getMonth() === 11 ? 0 : 1]));
  private readonly canImport = inject(AuthService).hasPermission(PERMISSIONS.compImport);
  protected readonly tabs = (['people', 'import'] as const).filter((key) => key !== 'import' || this.canImport).map((key) => ({ key, label: this.i18n.translate(`rewards.tabs.${key}`) }));
  protected readonly tab = computed(() => (this.canImport && this.ls.v('tab') === 'import' ? 'import' : 'people'));
  /** ПІБ у пошуку — лише в пам'яті вкладки, не в адресі. */
  protected readonly query = signal(this.memory.text(KEY, 'q'));

  protected readonly rows = signal<RewardRowDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(true);
  protected readonly failure = signal<'' | 'off' | 'error'>('');
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly allPicked = computed(() => this.rows().length > 0 && this.picked().size >= Math.min(this.rows().length, MAX_SEND));
  protected readonly shown = signal<RewardRowDto | null>(null);
  protected readonly preview = signal<RewardPreviewDto | null>(null);
  protected readonly previewFailed = signal(false);
  /** Нинішні цифри вже не ті, що отримав працівник. */
  protected readonly changed = computed(() => {
    const p = this.preview();
    return !!p?.sent && ((['monthlySalary', 'salaryTotal', 'months', 'courses', 'learningMinutes'] as const).some((k) => num(p.sent![k]) !== num(p.current[k]))
      || JSON.stringify(p.sent.parts) !== JSON.stringify(p.current.parts));
  });
  protected readonly confirming = signal<string[] | null>(null);
  protected readonly busy = signal(false);
  protected readonly columns: UiColumn[] = ['pick', 'fullName', 'departmentName', 'positionName', 'sentAt', 'openedAt']
    .map((key) => ({ key, header: this.i18n.translate(`rewards.columns.${key}`), ...(key === 'pick' ? { width: '90px' } : {}) }));
  private seq = 0;
  private previewSeq = 0;

  constructor() { this.load(true); }

  protected filter(p: Record<string, string>): void { void this.ls.set(p); this.load(true); }

  protected pickTab(tab: string): void { void this.ls.set({ tab: tab === 'import' ? tab : '' }); }

  protected find(q: string): void {
    const text = q.length < 2 ? '' : q;
    this.query.set(text);
    this.memory.setText(KEY, 'q', text);
    this.load(true);
  }

  protected load(reset: boolean): void {
    const at = ++this.seq;
    const year = Number(this.year());
    const state = this.ls.v('state');
    const cursor = reset ? null : this.cursor();
    this.loading.set(true);
    this.failure.set('');
    if (reset) this.picked.set(new Set());
    const call = this.query()
      ? this.api.searchRewards({ body: { year, query: this.query() } }, quiet())
      : this.api.listRewards({ year, limit: 50, ...(state ? { state } : {}), ...(cursor ? { cursor } : {}) }, quiet());
    call.subscribe({
      next: (p) => {
        if (at !== this.seq) return;
        this.loading.set(false);
        this.rows.update((l) => (reset ? p.items : [...l, ...p.items]));
        this.cursor.set(p.nextCursor);
        if (!this.query() && this.ls.pageLoaded(reset, !!p.nextCursor)) this.load(false);
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.loading.set(false);
        this.failure.set(e instanceof HttpErrorResponse && e.status === 404 ? 'off' : 'error');
      },
    });
  }

  protected toggle(id: string): void {
    this.picked.update((s) => {
      const next = new Set(s);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  }

  protected pickAll(): void { this.picked.set(this.allPicked() ? new Set() : new Set(this.rows().slice(0, MAX_SEND).map((r) => r.employmentId))); }

  protected open(row: RewardRowDto): void {
    const at = ++this.previewSeq;
    this.shown.set(row);
    this.preview.set(null);
    this.previewFailed.set(false);
    this.api.previewReward({ employmentId: row.employmentId, year: Number(this.year()) }, quiet()).subscribe({
      next: (p) => { if (at === this.previewSeq) this.preview.set(p); },
      error: () => { if (at === this.previewSeq) this.previewFailed.set(true); },
    });
  }

  protected closeConfirm(): void { if (!this.busy()) this.confirming.set(null); }

  protected send(ids: string[]): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.sendRewards({ body: { year: Number(this.year()), employmentIds: ids } }, quiet()).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.confirming.set(null);
        this.shown.set(null);
        this.toast.success(this.i18n.translate(num(r.skipped) ? 'rewards.sentSkipped' : 'rewards.sentDone', { sent: num(r.sent), skipped: num(r.skipped) }));
        this.load(true);
      },
      error: (e: unknown) => {
        this.busy.set(false);
        this.confirming.set(null);
        const s = e instanceof HttpErrorResponse ? e.status : -1;
        this.toast.error((s > 0 && (e as HttpErrorResponse).error?.title) || this.i18n.translate(s === 0 ? 'errors.network' : 'errors.generic'));
        if (s === 409 || s === 404) { this.shown.set(null); this.load(true); }
      },
    });
  }
}

/** Скільки людей приймає одне надсилання. */
const MAX_SEND = 200;
