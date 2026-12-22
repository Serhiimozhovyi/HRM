import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CompensationService, SalaryRangeDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { quiet } from '../hr-control/control-common';
import { uah } from '../payroll/payroll-common';
import { DimensionPicker, Option, isOff, rangeError } from './compensation-common';

/** Чинні вилки окладів (`comp.salary.read`). */
@Component({
  selector: 'app-salary-range-list',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiDataTable, UiCell, UiEmptyState, DimensionPicker],
  template: `
    @if (failure(); as f) {
      <ui-empty-state [icon]="f === 'off' ? 'info' : 'alert'" [title]="f === 'off' ? ('salaryRanges.off' | transloco) : f" [attr.data-test]="f === 'off' ? 'ranges-off' : 'ranges-error'">
        @if (f !== 'off') { <button uiButton type="button" (click)="load(true)">{{ 'salaryRanges.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      <div class="filters">
        <app-dimension-picker kind="position" [value]="ls.v('positionId')" [extra]="names()" [emptyLabel]="'salaryRanges.list.allPositions' | transloco" (valueChange)="filter($event)" />
      </div>
      <ui-data-table [caption]="'salaryRanges.tabs.list' | transloco" [columns]="columns" [rows]="rows()" rowKey="id" [loading]="loading()" [hasMore]="!!cursor()" (loadMore)="load(false)"
                     [emptyTitle]="(ls.v('positionId') ? 'salaryRanges.list.nothing' : 'salaryRanges.list.empty') | transloco" [emptyDescription]="(ls.v('positionId') ? 'salaryRanges.list.nothingText' : 'salaryRanges.list.emptyText') | transloco">
        <ng-template uiCell="positionName" let-r>{{ $any(r).positionName ?? ('salaryRanges.list.byGrade' | transloco) }}</ng-template>
        <ng-template uiCell="grade" let-r>{{ $any(r).grade ?? '—' }}</ng-template>
        <ng-template uiCell="enterpriseName" let-r>{{ $any(r).enterpriseName ?? ('salaryRanges.list.allEnterprises' | transloco) }}</ng-template>
        <ng-template uiCell="min" let-r>{{ uah($any(r).min) }}</ng-template>
        <ng-template uiCell="mid" let-r>{{ uah($any(r).mid) }}</ng-template>
        <ng-template uiCell="max" let-r>{{ uah($any(r).max) }}</ng-template>
        <ng-template uiCell="validFrom" let-r>{{ $any(r).validFrom | kyivDate }}</ng-template>
      </ui-data-table>
    }
  `,
  styles: `.filters { display: flex; flex-wrap: wrap; gap: 12px; margin-bottom: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SalaryRangeList implements OnInit {
  private readonly api = inject(CompensationService);
  private readonly i18n = inject(TranslocoService);
  protected readonly ls = listState('salary-ranges');
  protected readonly uah = uah;
  protected readonly rows = signal<SalaryRangeDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(true);
  protected readonly failure = signal('');
  /** Назви посад з уже завантажених рядків. */
  private readonly seen = signal<Record<string, string>>({});
  protected readonly names = computed<Option[]>(() => Object.entries(this.seen()).map(([key, label]) => ({ key, label })));
  protected readonly columns: UiColumn[] = ['positionName', 'grade', 'enterpriseName', 'min', 'mid', 'max', 'validFrom'].map((key) => ({ key, header: this.i18n.translate(`salaryRanges.list.columns.${key}`) }));
  private seq = 0;

  ngOnInit(): void { this.load(true); }

  protected filter(positionId: string): void { void this.ls.set({ positionId }); this.load(true); }

  protected load(reset: boolean): void {
    const at = ++this.seq;
    const cursor = reset ? null : this.cursor();
    const positionId = this.ls.v('positionId');
    this.loading.set(true);
    this.failure.set('');
    this.api.listSalaryRanges({ ...(positionId ? { positionId } : {}), ...(cursor ? { cursor } : {}) }, quiet()).subscribe({
      next: (p) => {
        if (at !== this.seq) return;
        this.loading.set(false);
        this.rows.update((l) => (reset ? p.items : [...l, ...p.items]));
        this.seen.update((s) => ({ ...s, ...Object.fromEntries(p.items.filter((r) => r.positionId && r.positionName).map((r) => [r.positionId, r.positionName])) }));
        this.cursor.set(p.nextCursor);
        if (this.ls.pageLoaded(reset, !!p.nextCursor)) this.load(false);
      },
      error: (e: unknown) => { if (at === this.seq) { this.loading.set(false); this.failure.set(isOff(e) ? 'off' : rangeError(this.i18n, e)); } },
    });
  }
}
