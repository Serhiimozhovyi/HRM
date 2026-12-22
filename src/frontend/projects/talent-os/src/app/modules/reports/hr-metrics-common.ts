import { SuppressedValueDto } from 'api';
import { num } from '../manager/manager-common';

export type HrMetricValues = Record<string, SuppressedValueDto>;
export type HrMetricUnit = 'pct' | 'int' | 'rate' | 'years' | 'days' | 'people';

const UNIT: Record<string, HrMetricUnit> = {
  'staffing_rate.value': 'pct', 'staffing_rate.vacant_share': 'pct', turnover: 'pct', 'turnover.exits': 'int', 'turnover.avg_headcount': 'people',
  early_turnover: 'pct', 'exit_reasons.known_share': 'pct', 'exit_bases.known_share': 'pct', 'absence.rate': 'pct', 'military.quota_used': 'pct',
  staffing_rate: 'rate', absent_rates: 'rate', fte: 'rate', headcount_avg: 'people', tenure: 'years', 'vacancies.avg_age_days': 'days',
};

export const metricUnit = (metric: string, comp: string): HrMetricUnit => UNIT[`${metric}.${comp}`] ?? UNIT[metric] ?? 'int';

const f = (digits: number) => new Intl.NumberFormat('uk-UA', { maximumFractionDigits: digits });
const whole = f(0), tenth = f(1), hundredth = f(2);

/** Число з одиницею; `null` — немає даних. */
export function formatMetric(value: number | string | null | undefined, unit: HrMetricUnit): string {
  if (value == null) return '—';
  const v = num(value);
  switch (unit) {
    case 'pct': return `${tenth.format(v)} %`;
    case 'years': return `${tenth.format(v)} р.`;
    case 'days': return `${whole.format(v)} дн.`;
    case 'rate': return hundredth.format(v);
    case 'people': return tenth.format(v);
    default: return whole.format(v);
  }
}

/** Плитка огляду: показник, складова й підпис (ключ `reports.hrMetrics.sub.<sub>`) з потрібними йому складовими. */
export interface HrMetricTile { metric: string; comp: string; sub?: string; needs?: string[] }
export interface HrMetricGroup { key: 'staff' | 'exits' | 'absence' | 'military'; tiles: HrMetricTile[] }

export const HR_METRIC_GROUPS: HrMetricGroup[] = [
  { key: 'staff', tiles: [
    { metric: 'staffing_rate', comp: 'value', sub: 'staffing', needs: ['filled', 'planned'] },
    { metric: 'staffing_rate', comp: 'vacant', sub: 'vacant', needs: ['vacant_share'] },
    { metric: 'staffing_rate', comp: 'over_plan', sub: 'overPlan' },
    { metric: 'staffing_deficit', comp: 'months_below', sub: 'deficit', needs: ['streak'] },
    { metric: 'headcount', comp: 'value', sub: 'headcount' },
    { metric: 'fte', comp: 'value', sub: 'fte' },
    { metric: 'headcount_avg', comp: 'value', sub: 'average' },
    { metric: 'vacancies', comp: 'open', sub: 'vacancies', needs: ['openings', 'over_90'] },
  ] },
  { key: 'exits', tiles: [
    { metric: 'turnover', comp: 'total', sub: 'turnover', needs: ['exits', 'avg_headcount'] },
    { metric: 'turnover', comp: 'voluntary', sub: 'ofAverage' },
    { metric: 'turnover', comp: 'involuntary', sub: 'ofAverage' },
    { metric: 'early_turnover', comp: 'rate', sub: 'early' },
    { metric: 'early_turnover', comp: 'rate_long', sub: 'earlyLong' },
    { metric: 'tenure', comp: 'leavers_years', sub: 'tenure', needs: ['active_years'] },
    { metric: 'exit_reasons', comp: 'known_share', sub: 'reasons' },
    { metric: 'exit_bases', comp: 'known_share', sub: 'bases' },
  ] },
  { key: 'absence', tiles: [
    { metric: 'absence', comp: 'rate', sub: 'absence' },
    { metric: 'absence', comp: 'long', sub: 'long' },
    { metric: 'absent_rates', comp: 'held', sub: 'held' },
    { metric: 'absent_rates', comp: 'uncovered', sub: 'uncovered', needs: ['replaced'] },
    { metric: 'absent_rates', comp: 'over_net', sub: 'overNet' },
  ] },
  { key: 'military', tiles: [
    { metric: 'military', comp: 'quota_used', sub: 'quota', needs: ['reserved', 'liable'] },
    { metric: 'military', comp: 'quota_left', sub: 'quotaLeft' },
    { metric: 'military', comp: 'reserved_ending_60', sub: 'ending' },
    { metric: 'military', comp: 'mobilized', sub: 'endOfPeriod' },
    { metric: 'military', comp: 'demobilized_active', sub: 'endOfPeriod' },
  ] },
];

/** Метрики, де складові — коди причин чи підстав (кількість звільнень), а назви приходять з відповіддю. */
export const CODED_METRICS = ['exit_reasons', 'exit_bases'];

export const addMonths = (month: string, n: number): string => {
  const [y, m] = month.split('-').map(Number);
  const i = y * 12 + (m - 1) + n;
  return `${Math.floor(i / 12)}-${String((i % 12) + 1).padStart(2, '0')}`;
};

/** Останній місяць періоду з опорним місяцем `anchor`, не пізніше поточного. */
export function lastMonth(period: string, anchor: string, current: string): string {
  const [y, m] = anchor.split('-').map(Number);
  const end = period === 'year' ? `${y}-12` : period === 'quarter' ? `${y}-${String(Math.ceil(m / 3) * 3).padStart(2, '0')}` : anchor;
  return end > current ? current : end;
}

/** Рівні поділки осі від нуля (або від від'ємного мінімуму) до максимуму. */
export function axisTicks(min: number, max: number): number[] {
  const lo = Math.min(0, min), hi = Math.max(0, max);
  const raw = (hi - lo || 1) / 4;
  const pow = 10 ** Math.floor(Math.log10(raw));
  const step = [1, 2, 2.5, 5, 10].map((k) => k * pow).find((s) => s >= raw - 1e-9) ?? 10 * pow;
  const ticks: number[] = [];
  for (let i = Math.floor(lo / step + 1e-9); ; i++) {
    ticks.push(Number((i * step).toFixed(6)));
    if (i * step >= hi - 1e-9) return ticks;
  }
}
