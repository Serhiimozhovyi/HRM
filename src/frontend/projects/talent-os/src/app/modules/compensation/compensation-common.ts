import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrMetricDimensionValueDto, ReportsService } from 'api';
import { UiFormField } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from '../hr-control/control-common';
import { problemCode } from '../payroll/payroll-common';

export interface Option { key: string; label: string }

/** Текст помилки: власний за кодом, інакше заголовок сервера, інакше загальний. */
export function rangeError(i18n: TranslocoService, e: unknown): string {
  const key = `salaryRanges.problems.${problemCode(e)}`;
  const own = problemCode(e) ? i18n.translate(key) : key;
  if (own !== key) return own;
  const s = e instanceof HttpErrorResponse ? e.status : -1;
  return (s > 0 && (e as HttpErrorResponse).error?.title) || i18n.translate(s === 0 ? 'errors.network' : s === 403 ? 'errors.forbidden' : 'errors.generic');
}
export const isOff = (e: unknown): boolean => problemCode(e) === 'feature_disabled';

/**
 * Вибір підприємства чи посади. Окремого довідника для C&B немає: назви беремо з розрізів HR-метрик (з будь-яким їхнім дозволом)
 * і з самих вилок (`extra`). Довідник віддає перші 50 назв, тож посади можна шукати.
 */
@Component({
  selector: 'app-dimension-picker',
  imports: [TranslocoPipe, UiFormField],
  template: `
    @if (kind() === 'position' && canSearch) {
      <ui-form-field #q [label]="'salaryRanges.picker.search' | transloco">
        <input [id]="q.controlId" type="search" maxlength="100" [value]="search()" (change)="find($any($event.target).value)" data-test="picker-search" />
      </ui-form-field>
    }
    <ui-form-field #s [label]="'salaryRanges.picker.' + kind() | transloco">
      <select [id]="s.controlId" (change)="valueChange.emit($any($event.target).value)" [attr.data-test]="'picker-' + kind()">
        <option value="" [selected]="!value()">{{ emptyLabel() }}</option>
        @for (o of options(); track o.key) { <option [value]="o.key" [selected]="o.key === value()">{{ o.label }}</option> }
      </select>
    </ui-form-field>
  `,
  styles: `:host { display: contents; } select, input { max-width: 280px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DimensionPicker implements OnInit {
  readonly kind = input.required<'enterprise' | 'position'>();
  readonly value = input('');
  readonly extra = input<readonly Option[]>([]);
  readonly emptyLabel = input('');
  readonly valueChange = output<string>();
  private readonly api = inject(ReportsService);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  protected readonly canSearch = [PERMISSIONS.hrMetricsRead, PERMISSIONS.hrMetricsExits, PERMISSIONS.hrMetricsAbsence, PERMISSIONS.hrMetricsMilitary].some((p) => this.auth.hasPermission(p));
  protected readonly search = signal('');
  private readonly found = signal<HrMetricDimensionValueDto[]>([]);
  private seq = 0;

  protected readonly options = computed<Option[]>(() => {
    const q = this.search().toLowerCase();
    const map = new Map<string, string>();
    for (const o of this.extra()) if (o.label.toLowerCase().includes(q)) map.set(o.key, o.label);
    for (const o of this.found()) map.set(o.key, o.label);
    const list = [...map].map(([key, label]) => ({ key, label })).sort((a, b) => a.label.localeCompare(b.label, 'uk'));
    // Обране раніше лишається видимим, навіть коли пошук його не повернув.
    const v = this.value();
    return !v || map.has(v) ? list : [{ key: v, label: this.extra().find((o) => o.key === v)?.label ?? this.i18n.translate('salaryRanges.picker.chosen') }, ...list];
  });

  ngOnInit(): void { this.find(''); }

  protected find(q: string): void {
    this.search.set(q.trim());
    if (!this.canSearch) return;
    const at = ++this.seq;
    this.api.listHrMetricDimensionValues({ kind: this.kind(), ...(q.trim() ? { q: q.trim() } : {}) }, quiet()).subscribe({
      next: (l) => { if (at === this.seq) this.found.set(l); },
      error: () => { if (at === this.seq) this.found.set([]); },
    });
  }
}
