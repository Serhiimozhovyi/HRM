import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningNeedCalcDto, LearningNeedDto, LearningNeedPersonDto, LearningNeedRowDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { DevelopmentNav } from './development-nav';

const POLL_MS = 4000;

/** Рядок потреби з ключем для таблиці. */
type NeedRow = LearningNeedRowDto & { rowKey: string };
type NeedView = Omit<LearningNeedDto, 'rows'> & { rows: NeedRow[] };

/**
 * «Потреба на рік» (ТЗ 8, БВ-10): кількості за видом і підприємством з останнього розрахунку, поіменна розгортка по рядку.
 * Розрахунок фоновий (джоба `development-need`): екран ставить запит і опитує статус, поки він `running`. Розгортку з ПІБ бачить
 * лише `development.events.manage`; `events.report` — кількості. Кластер підприємства Org поки не веде (Q-291) — «не визначено».
 */
@Component({
  selector: 'app-needs',
  imports: [RouterLink, DevelopmentNav, TranslocoPipe, KyivDatePipe, UiFormField, UiPageHeader, UiDataTable, UiCell, UiEmptyState, UiStatusBadge, UiDrawer, UiButton],
  template: `
    <ui-page-header [title]="'development.need.title' | transloco" [subtitle]="'development.need.subtitle' | transloco" />
    <app-development-nav />
    @if (off()) {
      <ui-empty-state icon="graduation" [title]="'development.need.title' | transloco" [description]="'development.need.off' | transloco" data-test="need-off" />
    } @else {
      <div class="bar">
        <ui-form-field #fy [label]="'development.need.year' | transloco">
          <select [id]="fy.controlId" [value]="year()" (change)="setYear($any($event.target).value)" data-test="need-year">
            @for (y of years; track y) { <option [value]="y" [selected]="y === year()">{{ y }}</option> }
          </select>
        </ui-form-field>
        @if (canCalculate) {
          <button uiButton variant="primary" type="button" [disabled]="running() || requesting()" (click)="calculate()" data-test="need-calc">
            {{ (need() ? 'development.need.recalculate' : 'development.need.calculate') | transloco }}
          </button>
        }
        @if (need(); as n) {
          @if (n.calc.calculatedAt) { <span class="muted" data-test="need-at">{{ 'development.need.calculatedAt' | transloco: { at: (n.calc.calculatedAt | kyivDate: true) } }}</span> }
        }
      </div>
      @if (running()) { <p class="note" role="status" data-test="need-running">{{ 'development.need.running' | transloco }}</p> }
      @if (failed()) { <p class="note warn" role="alert" data-test="need-failed">{{ 'development.need.failed' | transloco }}</p> }
      @if (running() && need()) { <p class="muted" data-test="need-previous">{{ 'development.need.previous' | transloco }}</p> }

      @if (loaded() && !need() && !running()) {
        <ui-empty-state icon="graduation" [title]="'development.need.empty.title' | transloco: { year: year() }"
                        [description]="(canCalculate ? 'development.need.empty.textManage' : 'development.need.empty.textReport') | transloco" data-test="need-empty" />
      }
      @if (need(); as n) {
        @if (n.partial) { <p class="muted" data-test="need-partial">{{ 'development.need.partial' | transloco }}</p> }
        @if (n.rows.length === 0) {
          <ui-empty-state icon="graduation" [title]="'development.need.title' | transloco" [description]="'development.need.empty.noRows' | transloco" data-test="need-no-rows">
            @if (canTypes) { <a routerLink="/development/training-types">{{ 'development.need.typesLink' | transloco }}</a> }
          </ui-empty-state>
        } @else {
          <ui-data-table [columns]="columns()" [rows]="n.rows" [caption]="'development.need.caption' | transloco" [clickable]="canExpand" [rowKey]="rowKey"
                         [activeKey]="drill() ? key(drill()!) : null" (rowActivate)="open($event)">
            <ng-template uiCell="cluster" let-row><span class="muted" data-test="need-cluster">{{ asRow(row).cluster ?? ('development.need.clusterUnknown' | transloco) }}</span></ng-template>
            <ng-template uiCell="peopleCount" let-row><strong>{{ asRow(row).peopleCount }}</strong></ng-template>
            <ng-template uiCell="coveredCount" let-row>{{ asRow(row).coveredCount ?? '—' }}</ng-template>
            <ng-template uiCell="leftCount" let-row><span [class.warn]="left(row) > 0" data-test="need-left">{{ left(row) }}</span></ng-template>
            <ng-template uiCell="validCount" let-row>{{ asRow(row).validCount ?? '—' }}</ng-template>
          </ui-data-table>
          <p class="total" data-test="need-total">{{ 'development.need.total' | transloco: { n: total() } }}</p>
        }
      }
    }
    @if (drill(); as d) {
      <ui-drawer [title]="d.courseTitle" [subtitle]="d.enterpriseName" [width]="640" (closed)="closeDrill()">
        <p class="muted">{{ 'development.need.drill.hint' | transloco }}</p>
        @if (people().length === 0 && !peopleLoading()) {
          <ui-empty-state icon="search" [title]="'development.need.drill.title' | transloco" [description]="'development.need.drill.empty' | transloco" />
        } @else {
          <ui-data-table [columns]="peopleColumns()" [rows]="people()" [caption]="'development.need.drill.title' | transloco" [loading]="peopleLoading()" [hasMore]="!!peopleCursor()"
                         rowKey="personId" (loadMore)="loadPeople(true)">
            <ng-template uiCell="validUntil" let-row>{{ asPerson(row).validUntil | kyivDate }}</ng-template>
            <ng-template uiCell="reason" let-row>
              <ui-status-badge [tone]="asPerson(row).reason === 'expiring' ? 'neutral' : 'accent'">{{ ('development.need.reason.' + asPerson(row).reason) | transloco }}</ui-status-badge>
            </ng-template>
          </ui-data-table>
        }
      </ui-drawer>
    }
  `,
  styles: `
    .bar { display: flex; gap: var(--space-3, 12px); align-items: end; margin-bottom: var(--space-3, 12px); flex-wrap: wrap; }
    .muted { color: var(--ui-mute); }
    .note { margin: 0 0 var(--space-3, 12px); }
    .warn { color: var(--ui-bad); }
    .total { margin: var(--space-3, 12px) 0 0; font-weight: 600; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Needs {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);
  private timer: ReturnType<typeof setTimeout> | undefined;

  protected readonly canCalculate = this.auth.hasPermission(PERMISSIONS.learningEventsManage);
  protected readonly canExpand = this.canCalculate;
  protected readonly canTypes = this.auth.hasPermission(PERMISSIONS.learningCatalogManage);
  private readonly thisYear = new Date().getFullYear();
  protected readonly years = Array.from({ length: 7 }, (_, i) => this.thisYear - 1 + i);
  protected readonly year = signal(this.thisYear);
  protected readonly latest = signal<LearningNeedCalcDto | null>(null);
  protected readonly need = signal<NeedView | null>(null);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly requesting = signal(false);
  protected readonly running = computed(() => this.latest()?.status === 'running');
  protected readonly failed = computed(() => this.latest()?.status === 'failed');
  protected readonly total = computed(() => (this.need()?.rows ?? []).reduce((sum, r) => sum + Number(r.peopleCount), 0));

  protected readonly drill = signal<NeedRow | null>(null);
  protected readonly people = signal<LearningNeedPersonDto[]>([]);
  protected readonly peopleCursor = signal<string | null>(null);
  protected readonly peopleLoading = signal(false);
  private peopleRequest = 0;

  protected readonly columns = computed<UiColumn[]>(() => [
    { key: 'courseTitle', header: this.t.translate('development.need.col.course') },
    { key: 'enterpriseName', header: this.t.translate('development.need.col.enterprise') },
    { key: 'cluster', header: this.t.translate('development.need.col.cluster'), width: '140px' },
    { key: 'peopleCount', header: this.t.translate('development.need.col.need'), width: '150px' },
    { key: 'coveredCount', header: this.t.translate('development.need.col.covered'), width: '120px' },
    { key: 'enrolledCount', header: this.t.translate('development.need.col.enrolled'), width: '150px' },
    { key: 'leftCount', header: this.t.translate('development.need.col.left'), width: '150px' },
    { key: 'validCount', header: this.t.translate('development.need.col.valid'), width: '150px' },
  ]);
  protected readonly peopleColumns = computed<UiColumn[]>(() => [
    { key: 'fullName', header: this.t.translate('development.need.drill.person') },
    { key: 'departmentName', header: this.t.translate('development.need.drill.department') },
    { key: 'positionName', header: this.t.translate('development.need.drill.position') },
    { key: 'validUntil', header: this.t.translate('development.need.drill.validUntil'), width: '120px' },
    { key: 'reason', header: this.t.translate('development.need.drill.reason'), width: '150px' },
  ]);
  protected readonly rowKey = 'rowKey';

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
    this.refresh();
  }

  protected asRow(row: unknown): LearningNeedRowDto { return row as LearningNeedRowDto; }
  /** Скільки людей із потреби ще не записано в жодну групу. */
  protected left(row: unknown): number { const r = row as LearningNeedRowDto; return Math.max(0, Number(r.peopleCount) - Number(r.enrolledCount ?? 0)); }
  protected asPerson(row: unknown): LearningNeedPersonDto { return row as LearningNeedPersonDto; }
  protected key(r: Pick<LearningNeedRowDto, 'courseId' | 'enterpriseId'>): string { return `${r.courseId}:${r.enterpriseId}`; }

  protected setYear(value: string): void {
    this.year.set(Number(value));
    this.closeDrill();
    this.need.set(null);
    this.latest.set(null);
    this.loaded.set(false);
    this.refresh();
  }

  protected calculate(): void {
    this.requesting.set(true);
    this.api.requestNeedCalc({ body: { year: this.year(), courseId: null } }).subscribe({
      next: () => {
        this.requesting.set(false);
        this.toast.success(this.t.translate('development.need.queued'));
        this.refresh();
      },
      error: () => this.requesting.set(false),
    });
  }

  /** Розрахунки року: найновіший задає статус, таблиця — з найновішого завершеного. Поки `running` — опитуємо. */
  private refresh(): void {
    clearTimeout(this.timer);
    const year = this.year();
    this.api.listNeedCalcs({ year }).subscribe({
      next: (list) => {
        if (year !== this.year()) return;
        const all = list.items.filter((c) => c.courseId === null);
        const latest = all[0] ?? null;
        this.latest.set(latest);
        const done = all.find((c) => c.status === 'done');
        if (latest?.status === 'running') this.timer = setTimeout(() => this.refresh(), POLL_MS);
        if (!done) {
          this.need.set(null);
          this.loaded.set(true);
          return;
        }
        if (this.need()?.calc.id === done.id) { this.loaded.set(true); return; }
        this.api.getNeedCalc({ calcId: done.id }).subscribe({
          next: (n) => {
            if (year !== this.year()) return;
            this.need.set({ ...n, rows: n.rows.map((r) => ({ ...r, rowKey: this.key(r) })) });
            this.loaded.set(true);
          },
          error: (e: unknown) => this.onError(e),
        });
      },
      error: (e: unknown) => this.onError(e),
    });
  }

  private onError(e: unknown): void {
    this.loaded.set(true);
    if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true);
  }

  protected open(row: unknown): void {
    if (!this.canExpand) return;
    this.drill.set(row as NeedRow);
    this.people.set([]);
    this.peopleCursor.set(null);
    this.loadPeople(false);
  }

  protected closeDrill(): void { this.drill.set(null); this.peopleRequest++; }

  protected loadPeople(more: boolean): void {
    const d = this.drill();
    const calc = this.need()?.calc;
    if (!d || !calc) return;
    const id = ++this.peopleRequest;
    this.peopleLoading.set(true);
    this.api.listNeedPeople({ calcId: calc.id, courseId: d.courseId, enterpriseId: d.enterpriseId, cursor: more ? this.peopleCursor() ?? undefined : undefined }).subscribe({
      next: (page) => {
        if (id !== this.peopleRequest) return;
        this.people.set(more ? [...this.people(), ...page.items] : page.items);
        this.peopleCursor.set(page.nextCursor ?? null);
        this.peopleLoading.set(false);
      },
      error: () => { if (id === this.peopleRequest) this.peopleLoading.set(false); },
    });
  }
}
