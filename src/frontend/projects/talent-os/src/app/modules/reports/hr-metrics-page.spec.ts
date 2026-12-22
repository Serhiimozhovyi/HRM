import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { ReportsService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { addMonths, axisTicks, formatMetric, lastMonth } from './hr-metrics-common';
import { HrMetricsPage } from './hr-metrics-page';

const v = (value: number | null) => ({ value, suppressed: false });
const hidden = { value: null, suppressed: true };
const CUTS = ['none', 'enterprise', 'department'];
const metric = (code: string, components: string[], over: Record<string, unknown> = {}) =>
  ({ code, title: `Назва ${code}`, formula: '', components, cuts: CUTS, filters: ['departmentId', 'enterpriseId'], periods: ['month'], sensitive: false, available: true, ...over });
const catalog = (over: Record<string, Record<string, unknown>> = {}) => ({
  minGroup: 5, earlyLeaveDays: 90, earlyLeaveDaysLong: 183, staffingMinPct: 85, militaryQuotaPct: 50, sensitiveDepths: [1, 2],
  metrics: [
    metric('staffing_rate', ['value', 'planned', 'filled', 'vacant', 'vacant_share', 'over_plan'], over['staffing_rate']),
    metric('turnover', ['total', 'exits', 'avg_headcount', 'voluntary', 'involuntary', 'unknown'], over['turnover']),
    metric('exit_reasons', ['known_share', 'exits'], { filters: ['departmentId'], ...over['exit_reasons'] }),
    metric('absence', ['rate', 'long'], { filters: ['departmentId'], ...over['absence'] }),
    metric('military', ['liable', 'reserved', 'quota_used', 'quota_left'], { cuts: ['none', 'enterprise'], filters: ['enterpriseId'], ...over['military'] }),
  ],
});
const summary = (over: Record<string, unknown> = {}) => ({
  period: 'month', anchor: '2026-12', monthStatus: 'open', builtAt: '2026-12-22T01:00:00Z', approximate: ['structure'], sources: null,
  workforce: { staffing_rate: { value: v(91), planned: v(100), filled: v(91), vacant: v(9), vacant_share: v(9), over_plan: v(3) }, turnover: { total: v(3.2), exits: v(3), avg_headcount: v(94) } },
  exits: { turnover: { voluntary: hidden, involuntary: v(0) }, exit_reasons: { known_share: v(60) } },
  absence: { rate: v(4.5), long: hidden }, absentRates: null, military: null, ...over,
});
const values = (over: Record<string, unknown> = {}) => ({
  metric: 'staffing_rate', period: 'month', anchor: '2026-12', cut: 'department', monthStatus: 'open', builtAt: null, approximate: [], componentLabels: {},
  cells: [{ key: 'd1', label: 'Елеватор', values: { value: v(80), planned: v(10), filled: v(8) } }], total: { values: { value: v(91), planned: v(100), filled: v(91) } }, ...over,
});
const series = { metric: 'staffing_rate', points: [
  { month: '2026-10', monthStatus: 'closed', approximate: [], values: { value: v(80) } }, { month: '2026-11', monthStatus: 'closed', approximate: [], values: { value: hidden } },
  { month: '2026-12', monthStatus: 'open', approximate: [], values: { value: v(91) } }] };
const fail = (status: number, code?: string) => vi.fn(() => throwError(() => new HttpErrorResponse({ status, error: { code } })));
const ALL = ['reports.metrics.read', 'reports.metrics.exits', 'reports.metrics.absence'];

describe('HrMetricsPage', () => {
  async function setup(api: Record<string, unknown> = {}, perms = ALL, query: Record<string, string> = {}) {
    const service = {
      getHrMetricCatalog: vi.fn(() => of(catalog({ military: { available: false } }))), getHrMetricSummary: vi.fn(() => of(summary())), getHrMetricValues: vi.fn(() => of(values())),
      getHrMetricSeries: vi.fn(() => of(series)), listHrMetricDimensionValues: vi.fn((p: { kind: string }) => of(p.kind === 'department' ? [{ kind: 'department', key: 'd1', label: 'Елеватор', parentKey: null, depth: 1 }] : [])), ...api,
    };
    const map = convertToParamMap(query);
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(perms), { provide: ReportsService, useValue: service },
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: map, pathFromRoot: [] } } }] });
    const fixture = TestBed.createComponent(HrMetricsPage);
    const settle = async () => { for (let i = 0; i < 6; i++) { await new Promise((r) => setTimeout(r)); await fixture.whenStable(); } };
    await settle();
    const el = fixture.nativeElement as HTMLElement;
    return { el, service, settle, q: (t: string) => el.querySelector<HTMLElement>(`[data-test="${t}"]`) };
  }

  it('відсоток показано з чисельником і знаменником; приховане — словом, а не нулем', async () => {
    const { el, q } = await setup();
    expect(q('tile-staffing_rate-value')?.textContent).toMatch(/91\s%/);
    expect(q('tile-staffing_rate-value')?.textContent).toContain('91 із 100 ставок');
    expect(q('tile-turnover-total')?.textContent).toContain('3 звільнень на 94 осіб');
    expect(q('tile-turnover-voluntary')?.textContent).toContain('приховано');
    expect(q('tile-turnover-involuntary')?.textContent).toMatch(/0\s%/);
    expect(q('metrics-approximate')?.textContent).toContain('поточні');
    expect(q('metrics-hidden-note')?.textContent).toContain('менше 5');
    expect(el.textContent).not.toMatch(/reports\.hrMetrics|null|undefined|NaN/);
  });

  it('групи без дозволу немає; чутлива секція null — пояснення, а не нулі', async () => {
    const a = await setup();
    expect(a.q('group-military')).toBeNull();
    TestBed.resetTestingModule();
    const b = await setup({ getHrMetricSummary: vi.fn(() => of(summary({ exits: null, absence: null }))) });
    expect(b.q('group-absence')?.querySelector('[data-test="group-off"]')).not.toBeNull();
    expect(b.q('tile-turnover-voluntary')).toBeNull();
    expect(b.q('group-exits')?.querySelector('[data-test="group-partial"]')).not.toBeNull();
  });

  it('графік: прихований місяць розриває лінію й має текстову підказку; поріг підписано', async () => {
    const { el, q } = await setup();
    expect(el.querySelectorAll('path.line').length).toBe(2);
    expect(q('point-2026-11')?.getAttribute('aria-label')).toBe('11.2026: приховано');
    expect(q('chart-threshold')).not.toBeNull();
    expect(q('cut-table')?.textContent).toContain('Елеватор');
    expect(q('cut-total')?.textContent).toContain('100');
  });

  it('стан з адреси йде в запити; вибір плитки перечитує лише показник', async () => {
    const { q, service, settle } = await setup({}, ALL, { period: 'year', month: '2026-03', departmentId: 'd1', m: 'turnover.total' });
    expect(service.getHrMetricSummary).toHaveBeenCalledWith({ period: 'year', anchor: '2026-03', departmentId: 'd1', enterpriseId: undefined }, expect.anything());
    expect(service.getHrMetricValues).toHaveBeenLastCalledWith(expect.objectContaining({ metric: 'turnover', cut: 'department', departmentId: 'd1' }), expect.anything());
    q('tile-absence-rate')!.click();
    await settle();
    expect(service.getHrMetricValues).toHaveBeenLastCalledWith(expect.objectContaining({ metric: 'absence' }), expect.anything());
    expect(service.getHrMetricSummary).toHaveBeenCalledTimes(1);
  });

  it('причини: назви з відповіді, частка від усіх звільнень, приховані — в кінці', async () => {
    const { el, q } = await setup({ getHrMetricValues: vi.fn(() => of(values({ metric: 'exit_reasons', componentLabels: { move: 'Переїзд', pay: 'Оплата праці' }, cells: [],
      total: { values: { known_share: v(60), exits: v(20), move: hidden, pay: v(8) } } }))) }, ALL, { m: 'exit_reasons.known_share' });
    expect([...el.querySelectorAll('[data-test^="coded-"]')].map((x) => x.getAttribute('data-test'))).toEqual(['coded-pay', 'coded-move']);
    expect(q('coded-pay')?.textContent).toMatch(/Оплата праці.*8.*40\s%/s);
    expect(q('coded-move')?.textContent).toContain('приховано');
  });

  it('фільтр, який показник не підтримує, не відкидається мовчки', async () => {
    const { q, service } = await setup({}, ALL, { enterpriseId: 'e1', m: 'absence.rate' });
    expect(q('detail-problem')?.textContent).toContain('фільтр не діє');
    expect(service.getHrMetricValues).not.toHaveBeenCalled();
  });

  it('вид плинності з фільтром підприємства: пояснення, а не «даних немає»', async () => {
    const { q } = await setup({ getHrMetricValues: vi.fn(() => of(values({ metric: 'turnover', total: { values: { total: v(3), exits: v(3), avg_headcount: v(94) } } }))) }, ALL, { enterpriseId: 'e1', m: 'turnover.voluntary' });
    expect(q('detail-problem')?.textContent).toContain('фільтр не діє');
  });

  it('лише військовий дозвіл: огляд — з окремого показника, без запиту зведення', async () => {
    const off = { available: false };
    const { q, service } = await setup({ getHrMetricCatalog: vi.fn(() => of(catalog({ staffing_rate: off, turnover: off, exit_reasons: off, absence: off }))),
      getHrMetricValues: vi.fn(() => of(values({ metric: 'military', cells: [], total: { values: { liable: v(41), reserved: v(12), quota_used: v(29.3), quota_left: v(8) } } }))) }, ['reports.metrics.military']);
    expect(service.getHrMetricSummary).not.toHaveBeenCalled();
    expect(q('tile-military-quota_used')?.textContent).toMatch(/29,3\s%/);
    expect(q('tile-military-quota_used')?.textContent).toContain('12 із 41');
    expect(q('group-staff')).toBeNull();
  });

  it('військовий дозвіл лише на підрозділ: пояснення без кнопки скидання фільтрів', async () => {
    const { q } = await setup({ getHrMetricValues: fail(404, 'hr_metric_enterprise_not_found') }, ['reports.metrics.military']);
    expect(q('metrics-no-scope')?.textContent).toContain('на все підприємство');
    expect(q('metrics-not-found')).toBeNull();
  });

  it('вимкнений розділ, чужий підрозділ і збій — різні стани без чисел', async () => {
    const off = await setup({ getHrMetricCatalog: fail(404) });
    expect(off.q('metrics-off')).not.toBeNull();
    TestBed.resetTestingModule();
    const foreign = await setup({ getHrMetricSummary: fail(404) }, ALL, { departmentId: 'x' });
    expect(foreign.q('metrics-not-found')).not.toBeNull();
    expect(foreign.q('group-staff')).toBeNull();
    TestBed.resetTestingModule();
    expect((await setup({ getHrMetricSummary: fail(500) })).q('metrics-error')).not.toBeNull();
    TestBed.resetTestingModule();
    expect((await setup({ getHrMetricValues: fail(400, 'hr_metric_too_many_cells') })).q('detail-problem')?.textContent).toContain('Забагато рядків');
  });
});

describe('hr-metrics-common', () => {
  it('формати, місяці й поділки осі', () => {
    expect(formatMetric(null, 'pct')).toBe('—');
    expect(formatMetric('91.25', 'pct')).toMatch(/^91,3\s%$/);
    expect(formatMetric(0.25, 'rate')).toBe('0,25');
    expect(addMonths('2026-01', -11)).toBe('2025-02');
    expect(addMonths('2026-12', 1)).toBe('2027-01');
    expect(lastMonth('quarter', '2026-04', '2026-12')).toBe('2026-06');
    expect(lastMonth('year', '2026-04', '2026-12')).toBe('2026-12');
    expect(lastMonth('year', '2026-04', '2026-10')).toBe('2026-10');
    expect(axisTicks(0, 91)).toEqual([0, 25, 50, 75, 100]);
    expect(axisTicks(-3, 8)[0]).toBeLessThanOrEqual(-3);
    expect(axisTicks(0, 0)[0]).toBe(0);
  });
});
