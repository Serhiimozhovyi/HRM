import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { BelowSalaryRangeRowDto, CompensationService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { num } from '../manager/manager-common';
import { alertMonth } from './hr-alert-action';

const quiet = () => new HttpContext().set(SILENT_ERRORS, true);
const PAGE = 50;

/**
 * Реєстр «Нижче зарплатної вилки» (F-303): лише за `comp.salary.read`. Місяць знімка — з відповіді `listBelowSalaryRange`,
 * а не з алерту; «знімка немає» і «нуль рядків» — різні стани. За відмови рядки й місяць очищаються, ширша область не підставляється.
 */
@Component({
  selector: 'app-below-range-registry',
  imports: [TranslocoPipe, UiButton, UiCell, UiDataTable, UiEmptyState],
  template: `
    <section class="card" data-test="below-range" [attr.aria-label]="'reports.belowRange.title' | transloco">
      <header class="hd">
        <h2>{{ 'reports.belowRange.title' | transloco }}</h2>
        @if (month(); as m) { <span class="ui-mute small" data-test="below-month">{{ 'reports.belowRange.month' | transloco: { month: fmtMonth(m) } }}</span> }
      </header>
      @switch (state()) {
        @case ('loading') { <div class="skel" aria-hidden="true" data-test="below-loading"><span></span><span></span></div> }
        @case ('error') {
          <div class="state" role="alert" data-test="below-error"><p>{{ 'reports.belowRange.error' | transloco }}</p>
            <button uiButton size="sm" type="button" (click)="load(true)" data-test="below-retry">{{ 'home.queue.common.retry' | transloco }}</button></div>
        }
        @case ('forbidden') { <p class="ui-mute" data-test="below-forbidden">{{ 'reports.belowRange.forbidden' | transloco }}</p> }
        @case ('off') { <p class="ui-mute" data-test="below-off">{{ 'reports.belowRange.off' | transloco }}</p> }
        @case ('noSnapshot') { <ui-empty-state icon="info" [title]="'reports.belowRange.noSnapshot' | transloco" data-test="below-no-snapshot" /> }
        @default {
          @if (rows().length === 0) {
            <ui-empty-state icon="circle-check" [title]="'reports.belowRange.empty' | transloco" data-test="below-empty" />
          } @else {
            <ui-data-table [caption]="'reports.belowRange.title' | transloco" [columns]="columns" [rows]="rows()" [hasMore]="cursor() !== null"
                           [loading]="busy()" [loadMoreLabel]="'reports.belowRange.more' | transloco" [loadingLabel]="'app.loading' | transloco"
                           (loadMore)="load(false)" data-test="below-table">
              <ng-template uiCell="person" let-row><strong>{{ $any(row).fullName }}</strong></ng-template>
              <ng-template uiCell="salary" let-row>{{ money($any(row).salary) }}</ng-template>
              <ng-template uiCell="rangeMin" let-row>{{ money($any(row).rangeMin) }}</ng-template>
              <ng-template uiCell="difference" let-row><span class="bad">−{{ money($any(row).difference) }}</span></ng-template>
            </ui-data-table>
          }
        }
      }
    </section>
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 14px; font-size: 13px; margin-bottom: 12px; }
    .hd { display: flex; align-items: baseline; gap: 12px; margin-bottom: 8px; } h2 { font-size: 14px; font-weight: 600; margin: 0; } .small { font-size: 12px; }
    .state { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; } p { margin: 0; } .bad { color: var(--ui-bad); }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 36px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class BelowRangeRegistry implements OnInit {
  private readonly api = inject(CompensationService);
  private readonly i18n = inject(TranslocoService);
  protected readonly state = signal<'loading' | 'ready' | 'error' | 'forbidden' | 'off' | 'noSnapshot'>('loading');
  protected readonly rows = signal<BelowSalaryRangeRowDto[]>([]);
  protected readonly month = signal<string | null>(null);
  protected readonly cursor = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly fmtMonth = alertMonth;
  protected readonly columns: UiColumn[] = (['person', 'positionName', 'departmentName', 'salary', 'rangeMin', 'difference'] as const).map((k) => ({
    key: k, header: this.i18n.translate(`reports.belowRange.columns.${k}`), mono: k === 'salary' || k === 'rangeMin' || k === 'difference',
  }));
  private seq = 0;

  ngOnInit(): void { this.load(true); }

  protected money(v: number | string): string {
    return new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 0 }).format(num(v)) + ' ₴';
  }

  load(fresh: boolean): void {
    const at = ++this.seq;
    if (fresh) { this.state.set('loading'); this.rows.set([]); this.month.set(null); this.cursor.set(null); }
    this.busy.set(true);
    this.api.listBelowSalaryRange({ limit: PAGE, ...(fresh ? {} : { cursor: this.cursor() ?? undefined }) }, quiet()).subscribe({
      next: (p) => {
        if (at !== this.seq) return;
        this.busy.set(false);
        this.rows.update((r) => (fresh ? p.items : [...r, ...p.items]));
        this.month.set(p.month);
        this.cursor.set(p.nextCursor);
        this.state.set(p.month === null ? 'noSnapshot' : 'ready');
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.busy.set(false);
        // Відмова: персональні рядки й місяць не лишаються на екрані.
        this.rows.set([]); this.month.set(null); this.cursor.set(null);
        const s = e instanceof HttpErrorResponse ? e.status : 0;
        this.state.set(s === 403 ? 'forbidden' : s === 404 ? 'off' : 'error');
      },
    });
  }
}
