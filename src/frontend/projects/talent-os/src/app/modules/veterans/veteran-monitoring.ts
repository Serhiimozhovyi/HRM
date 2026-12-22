import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranMonitoringRunDto, VeteranSourceDto, VeteransService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiTabs, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from '../hr-control/control-common';
import { Attempt, DESK_STYLES, RUN_TONE, SOURCE_TONE, deskCode, deskError, httpStatus, loadFailure } from './veterans-desk';

const splitDomains = (v: string): string[] => v.split(/[\s,;]+/).map((x) => x.trim().toLowerCase()).filter(Boolean);

/** Нове джерело чи зміна наявного. */
@Component({
  selector: 'app-veteran-source-form',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField],
  template: `
    <ui-drawer [title]="(source() ? 'veteransDesk.source.editTitle' : 'veteransDesk.source.newTitle') | transloco" (closed)="closed.emit()">
      <form class="form" id="veteran-source-form" (submit)="$event.preventDefault(); save()">
        <ui-form-field #n [label]="'veteransDesk.source.name' | transloco" [required]="true" [error]="submitted() && !name().trim() ? ('app.required' | transloco) : ''">
          <input [id]="n.controlId" type="text" maxlength="120" [value]="name()" (input)="name.set($any($event.target).value)" data-test="source-name" />
        </ui-form-field>
        <ui-form-field #u [label]="'veteransDesk.source.url' | transloco" [required]="true" [hint]="'veteransDesk.source.urlHint' | transloco" [error]="submitted() && !validUrl() ? ('veteransDesk.postForm.badUrl' | transloco) : ''">
          <input [id]="u.controlId" type="url" maxlength="2000" [value]="url()" (input)="url.set($any($event.target).value)" data-test="source-url" />
        </ui-form-field>
        <ui-form-field #k [label]="'veteransDesk.source.kind' | transloco">
          <select [id]="k.controlId" (change)="kind.set($any($event.target).value)" data-test="source-kind">
            @for (x of ['site', 'facebook']; track x) { <option [value]="x" [selected]="x === kind()">{{ 'veteransDesk.sourceKinds.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #d [label]="'veteransDesk.source.domains' | transloco" [hint]="'veteransDesk.source.domainsHint' | transloco">
          <input [id]="d.controlId" type="text" [value]="domains()" (input)="domains.set($any($event.target).value)" data-test="source-domains" />
        </ui-form-field>
        <label class="check"><input type="checkbox" [checked]="active()" (change)="active.set(!active())" data-test="source-active" />{{ 'veteransDesk.source.active' | transloco }}</label>
        @if (error()) { <p class="err" role="alert" data-test="source-error">{{ error() }}</p> }
      </form>
      <button uiDrawerActions uiButton variant="primary" type="submit" form="veteran-source-form" [disabled]="saving()" data-test="source-save">{{ 'app.save' | transloco }}</button>
      <button uiDrawerActions uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
    </ui-drawer>
  `,
  styles: DESK_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranSourceForm implements OnInit {
  readonly source = input<VeteranSourceDto | null>(null);
  readonly closed = output<void>();
  readonly saved = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly name = signal('');
  protected readonly url = signal('');
  protected readonly kind = signal('site');
  protected readonly domains = signal('');
  protected readonly active = signal(true);
  protected readonly submitted = signal(false);
  protected readonly saving = signal(false);
  protected readonly error = signal('');
  protected readonly validUrl = computed(() => { try { return new URL(this.url().trim()).protocol === 'https:'; } catch { return false; } });

  ngOnInit(): void {
    const s = this.source();
    if (!s) return;
    this.name.set(s.name); this.url.set(s.url); this.kind.set(s.kind); this.domains.set(s.domains.join(', ')); this.active.set(s.active);
  }

  protected save(): void {
    this.submitted.set(true);
    if (this.saving() || !this.name().trim() || !this.validUrl()) return;
    const s = this.source();
    const url = this.url().trim();
    const list = splitDomains(this.domains());
    const same = !!s && list.join() === s.domains.join();
    // Домени без змін не надсилаємо: за нової адреси сервер візьме домен з неї, за старої лишить наявні.
    const body = { name: this.name().trim(), url: s && url === s.url ? null : url, kind: this.kind(), domains: same || !list.length ? null : list, active: this.active() };
    this.saving.set(true);
    this.error.set('');
    const call = s ? this.api.updateVeteranSource({ id: s.id, body }, quiet()) : this.api.createVeteranSource({ body }, quiet());
    call.subscribe({
      next: () => { this.toast.success(this.i18n.translate('veteransDesk.source.done')); this.saved.emit(); },
      error: (e: unknown) => { this.saving.set(false); this.error.set(deskError(this.i18n, e)); },
    });
  }
}

/** Моніторинг офіційних джерел (сюди ведуть повідомлення про невдалу перевірку): перевірки й список джерел. */
@Component({
  selector: 'app-veteran-monitoring',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiTabs, UiDataTable, UiCell, UiStatusBadge, UiEmptyState, VeteranSourceForm],
  template: `
    <ui-page-header [title]="'veteransDesk.monitoring.title' | transloco" [subtitle]="'veteransDesk.monitoring.subtitle' | transloco">
      <a uiButton variant="ghost" routerLink="/veterans">{{ 'veteransDesk.toQueues' | transloco }}</a>
      @if (canManage && !failure()) {
        <button uiButton type="button" (click)="editing.set({ source: null })" data-test="source-new">{{ 'veteransDesk.source.add' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="starting() || running()" (click)="start()" data-test="run-start">{{ (running() ? 'veteransDesk.monitoring.running' : 'veteransDesk.monitoring.start') | transloco }}</button>
      }
    </ui-page-header>
    @if (failure(); as f) {
      <ui-empty-state [icon]="f === 'error' ? 'alert' : 'info'" [title]="'veteransDesk.failure.' + f | transloco" [attr.data-test]="'monitoring-' + f">
        @if (f === 'error') { <button uiButton type="button" (click)="reload()">{{ 'veteransDesk.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      @if (error()) { <p class="err" role="alert" data-test="run-error">{{ error() }}</p> }
      <ui-tabs [tabs]="tabs()" [selected]="tab()" idPrefix="veteran-monitoring" (selectedChange)="ls.set({ tab: $event })" />
      <div class="panel" role="tabpanel" [id]="'veteran-monitoring-panel-' + tab()" [attr.aria-labelledby]="'veteran-monitoring-tab-' + tab()">
        @if (tab() === 'sources') {
          <ui-data-table [caption]="'veteransDesk.monitoring.sources' | transloco" [columns]="sourceColumns" [rows]="sources()" [loading]="loading()" rowKey="id"
                         [emptyTitle]="'veteransDesk.source.empty' | transloco" [emptyDescription]="'veteransDesk.source.emptyText' | transloco">
            <ng-template uiCell="name" let-s><a [href]="$any(s).url" target="_blank" rel="noopener noreferrer">{{ $any(s).name }}</a></ng-template>
            <ng-template uiCell="kind" let-s>{{ 'veteransDesk.sourceKinds.' + $any(s).kind | transloco }}</ng-template>
            <ng-template uiCell="active" let-s>{{ ($any(s).active ? 'veteransDesk.source.on' : 'veteransDesk.source.off') | transloco }}</ng-template>
            <ng-template uiCell="last" let-s>
              @if ($any(s).lastStatus) { <ui-status-badge [tone]="sourceTone($any(s).lastStatus)">{{ 'veteransDesk.sourceStatuses.' + $any(s).lastStatus | transloco }}</ui-status-badge> {{ $any(s).lastCheckedAt | kyivDate: true }}
                @if ($any(s).lastNote) { <div class="ui-mute">{{ $any(s).lastNote }}</div> } }
              @else { <span class="ui-mute">{{ 'veteransDesk.source.never' | transloco }}</span> }
            </ng-template>
            <ng-template uiCell="actions" let-s><button uiButton size="sm" type="button" (click)="editing.set({ source: $any(s) })" data-test="source-edit">{{ 'veteransDesk.source.edit' | transloco }}</button></ng-template>
          </ui-data-table>
        } @else {
          <div class="row"><button uiButton size="sm" type="button" [disabled]="loading()" (click)="reload()" data-test="runs-refresh">{{ 'veteransDesk.monitoring.refresh' | transloco }}</button></div>
          <ui-data-table [caption]="'veteransDesk.monitoring.runs' | transloco" [columns]="runColumns" [rows]="runs()" [loading]="loading()" [hasMore]="!!cursor()" rowKey="id"
                         [emptyTitle]="'veteransDesk.monitoring.empty' | transloco" [emptyDescription]="'veteransDesk.monitoring.emptyText' | transloco" (loadMore)="loadRuns(false)">
            <ng-template uiCell="createdAt" let-r>{{ $any(r).createdAt | kyivDate: true }}</ng-template>
            <ng-template uiCell="trigger" let-r>{{ 'veteransDesk.triggers.' + $any(r).trigger | transloco }}</ng-template>
            <ng-template uiCell="status" let-r><ui-status-badge [tone]="runTone($any(r).status)">{{ 'veteransDesk.runStatuses.' + $any(r).status | transloco }}</ui-status-badge></ng-template>
            <ng-template uiCell="finishedAt" let-r>{{ ($any(r).finishedAt | kyivDate: true) || '—' }}</ng-template>
          </ui-data-table>
        }
      </div>
    }
    @if (editing(); as e) { <app-veteran-source-form [source]="e.source" (closed)="editing.set(null)" (saved)="editing.set(null); ls.set({ tab: 'sources' }); loadSources()" /> }
  `,
  styles: `.panel { padding-top: 12px; } .row { margin-bottom: 8px; } .err { color: var(--ui-bad); margin-bottom: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranMonitoring implements OnInit {
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly attempt = new Attempt();
  protected readonly ls = listState('veteran-monitoring', { tab: 'runs' });
  protected readonly canManage = inject(AuthService).hasPermission(PERMISSIONS.veteransMonitoringManage);
  protected readonly tab = computed(() => (this.ls.v('tab') === 'sources' ? 'sources' : 'runs'));
  protected readonly sources = signal<VeteranSourceDto[]>([]);
  protected readonly runs = signal<VeteranMonitoringRunDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly tabs = computed(() => [
    { key: 'runs', label: this.i18n.translate('veteransDesk.monitoring.runs') },
    { key: 'sources', label: this.i18n.translate('veteransDesk.monitoring.sources'), count: this.sources().length },
  ]);
  protected readonly sourceColumns = this.columns('source', ['name', 'kind', 'active', 'last', ...(this.canManage ? ['actions'] : [])]);
  protected readonly runColumns = this.columns('monitoring', ['createdAt', 'trigger', 'status', 'reviewedCount', 'newCount', 'draftedCount', 'skippedCount', 'finishedAt']);
  protected readonly loading = signal(true);
  protected readonly starting = signal(false);
  protected readonly failure = signal<'off' | 'missing' | 'error' | null>(null);
  protected readonly error = signal('');
  protected readonly editing = signal<{ source: VeteranSourceDto | null } | null>(null);
  protected readonly running = computed(() => this.runs().some((r) => r.status === 'queued' || r.status === 'running'));
  private seq = 0;

  ngOnInit(): void { this.reload(); }

  private columns(block: string, keys: string[]): UiColumn[] { return keys.map((key) => ({ key, header: this.i18n.translate(`veteransDesk.${block}.columns.${key}`) })); }
  protected runTone(s: string) { return RUN_TONE[s] ?? 'neutral'; }
  protected sourceTone(s: string) { return SOURCE_TONE[s] ?? 'neutral'; }

  protected reload(): void { this.failure.set(null); this.error.set(''); this.loadSources(); this.loadRuns(true); }

  protected loadSources(): void {
    this.api.listVeteranSources({}, quiet()).subscribe({ next: (l) => this.sources.set(l), error: (e: unknown) => this.failure.set(loadFailure(e)) });
  }

  protected loadRuns(reset: boolean): void {
    const at = ++this.seq;
    const cursor = reset ? null : this.cursor();
    this.loading.set(true);
    this.api.listVeteranMonitoringRuns(cursor ? { cursor } : {}, quiet()).subscribe({
      next: (p) => {
        if (at !== this.seq) return;
        this.loading.set(false);
        this.runs.update((l) => (reset ? p.items : [...l, ...p.items]));
        this.cursor.set(p.nextCursor);
      },
      error: (e: unknown) => { if (at === this.seq) { this.loading.set(false); this.failure.set(loadFailure(e)); } },
    });
  }

  protected start(): void {
    if (this.starting() || this.running()) return;
    this.starting.set(true);
    this.error.set('');
    this.api.startVeteranMonitoringRun({ 'Idempotency-Key': this.attempt.keyFor('run') }, quiet()).subscribe({
      next: () => {
        this.attempt.done();
        this.starting.set(false);
        this.toast.success(this.i18n.translate('veteransDesk.monitoring.started'));
        void this.ls.set({ tab: 'runs' });
        this.loadRuns(true);
      },
      error: (e: unknown) => {
        this.starting.set(false);
        // Відповідь отримано: наступна спроба нова. Без відповіді ключ лишається, щоб не поставити другу перевірку.
        if (httpStatus(e) > 0 && httpStatus(e) < 500) this.attempt.done();
        this.error.set(deskCode(e) === 'feature_disabled' ? this.i18n.translate('veteransDesk.monitoring.aiOff') : deskError(this.i18n, e));
        if (httpStatus(e) === 409) this.loadRuns(true);
      },
    });
  }
}
