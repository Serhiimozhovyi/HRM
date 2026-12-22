import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CompensationService, SalaryRangeDto, SalaryStatsResult } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { num, quiet } from '../hr-control/control-common';
import { kyivToday } from '../manager/manager-common';
import { monthLabel, uah } from '../payroll/payroll-common';
import { addMonths } from '../reports/hr-metrics-common';
import { DimensionPicker, Option, isOff, rangeError } from './compensation-common';

const MONTHS_BACK = 24;

/**
 * Статистика окладів (`comp.salary.stats`): посади одного підприємства або одна посада на різних підприємствах. Кожен перегляд сервер пише
 * в журнал доступу, тож дані читаємо лише на кнопку «Показати». Мала група — слово «приховано», а не нуль.
 */
@Component({
  selector: 'app-salary-stats',
  imports: [TranslocoPipe, UiButton, UiFormField, UiDataTable, UiCell, UiEmptyState, DimensionPicker],
  template: `
    @if (off()) { <ui-empty-state icon="info" [title]="'salaryRanges.off' | transloco" data-test="stats-off" /> } @else {
      <form class="filters" (submit)="$event.preventDefault(); show()">
        <ui-form-field #m [label]="'salaryRanges.stats.month' | transloco">
          <select [id]="m.controlId" (change)="change({ month: $any($event.target).value })" data-test="stats-month">
            @for (x of months; track x) { <option [value]="x" [selected]="x === month()">{{ monthLabel(x) }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #c [label]="'salaryRanges.stats.cut' | transloco">
          <select [id]="c.controlId" (change)="change({ cut: $any($event.target).value })" data-test="stats-cut">
            @for (x of ['position', 'enterprise']; track x) { <option [value]="x" [selected]="x === cut()">{{ 'salaryRanges.stats.cuts.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (cut() === 'position') {
          <app-dimension-picker kind="enterprise" [value]="ls.v('enterpriseId')" [extra]="enterprises()" [emptyLabel]="'salaryRanges.picker.choose' | transloco" (valueChange)="change({ enterpriseId: $event })" />
        } @else {
          <app-dimension-picker kind="position" [value]="ls.v('statPositionId')" [extra]="positions()" [emptyLabel]="'salaryRanges.picker.choose' | transloco" (valueChange)="change({ statPositionId: $event })" />
        }
        <button uiButton variant="primary" type="submit" [disabled]="loading() || !target()" data-test="stats-show">{{ 'salaryRanges.stats.show' | transloco }}</button>
      </form>
      <p class="mute">{{ 'salaryRanges.stats.logged' | transloco }}</p>
      @if (error(); as e) { <p class="err" role="alert" data-test="stats-error">{{ e }}</p> }
      @if (loading() || result()) {
        <ui-data-table [caption]="'salaryRanges.tabs.stats' | transloco" [columns]="columns()" [rows]="result()?.cells ?? []" rowKey="key" [loading]="loading()"
                       [emptyTitle]="'salaryRanges.stats.empty' | transloco" [emptyDescription]="'salaryRanges.stats.emptyText' | transloco">
          @for (k of numbers; track k) {
            <ng-template [uiCell]="k" let-r>
              @if ($any(r).suppressed) { <span class="mute">{{ 'salaryRanges.stats.hidden' | transloco }}</span> }
              @else if (k === 'n' || k === 'belowRange') { {{ $any(r)[k] ?? '—' }} } @else { {{ uah($any(r)[k]) }} }
            </ng-template>
          }
        </ui-data-table>
        @if (result(); as r) { <p class="mute" data-test="stats-note">{{ 'salaryRanges.stats.note' | transloco: { n: num(r.minGroup), month: monthLabel(r.month) } }}</p> }
      }
    }
  `,
  styles: `.filters { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; margin-bottom: 8px; } p { margin: 8px 0; font-size: 13px; } .mute { color: var(--ui-mute); } .err { color: var(--ui-bad); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SalaryStats implements OnInit {
  private readonly api = inject(CompensationService);
  private readonly i18n = inject(TranslocoService);
  private readonly readsRanges = inject(AuthService).hasPermission(PERMISSIONS.salaryRead);
  protected readonly ls = listState('salary-stats', { cut: 'position' });
  protected readonly num = num;
  protected readonly uah = uah;
  protected readonly monthLabel = monthLabel;
  protected readonly numbers = ['n', 'median', 'mean', 'min', 'max', 'belowRange'];
  protected readonly months = Array.from({ length: MONTHS_BACK }, (_, i) => addMonths(kyivToday().slice(0, 7), -i));
  protected readonly month = computed(() => (this.months.includes(this.ls.v('month')) ? this.ls.v('month') : this.months[0]));
  protected readonly cut = computed(() => (this.ls.v('cut') === 'enterprise' ? 'enterprise' : 'position'));
  protected readonly target = computed(() => this.ls.v(this.cut() === 'position' ? 'enterpriseId' : 'statPositionId'));
  protected readonly columns = computed<UiColumn[]>(() => ['label', ...this.numbers].map((key) => ({ key, header: this.i18n.translate(key === 'label' ? `salaryRanges.picker.${this.cut()}` : `salaryRanges.stats.columns.${key}`) })));
  private readonly ranges = signal<SalaryRangeDto[]>([]);
  protected readonly enterprises = computed(() => this.names('enterpriseId', 'enterpriseName'));
  protected readonly positions = computed(() => this.names('positionId', 'positionName'));
  protected readonly result = signal<SalaryStatsResult | null>(null);
  protected readonly loading = signal(false);
  protected readonly off = signal(false);
  protected readonly error = signal('');
  private seq = 0;

  ngOnInit(): void {
    // Лише назви для вибору; без права на вилки обходимося довідником HR-метрик.
    if (this.readsRanges) this.api.listSalaryRanges({ limit: 500 }, quiet()).subscribe({ next: (p) => this.ranges.set(p.items), error: () => undefined });
  }

  private names(id: 'enterpriseId' | 'positionId', name: 'enterpriseName' | 'positionName'): Option[] {
    return [...new Map(this.ranges().filter((r) => r[id] && r[name]).map((r) => [r[id]!, r[name]!]))].map(([key, label]) => ({ key, label }));
  }

  /** Інший вибір: старі числа вже не про нього. */
  protected change(patch: Record<string, string>): void {
    this.seq++;
    this.loading.set(false);
    this.result.set(null);
    this.error.set('');
    void this.ls.set(patch);
  }

  protected show(): void {
    const target = this.target();
    if (this.loading() || !target) return;
    const at = ++this.seq;
    this.loading.set(true);
    this.result.set(null);
    this.error.set('');
    this.api.getSalaryStats({ asOf: this.month(), cut: this.cut(), ...(this.cut() === 'position' ? { enterpriseId: target } : { positionId: target }) }, quiet()).subscribe({
      next: (r) => { if (at === this.seq) { this.loading.set(false); this.result.set(r); } },
      error: (e: unknown) => { if (at === this.seq) { this.loading.set(false); if (isOff(e)) this.off.set(true); else this.error.set(rangeError(this.i18n, e)); } },
    });
  }
}
