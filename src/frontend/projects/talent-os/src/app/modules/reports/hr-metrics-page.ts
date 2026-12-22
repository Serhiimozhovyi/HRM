import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, ElementRef, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrMetricCatalogDto, HrMetricDefinitionDto, HrMetricDimensionValueDto, HrMetricSummaryDto, HrMetricValuesResult, ReportsService, SuppressedValueDto } from 'api';
import { firstValueFrom } from 'rxjs';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { num } from '../manager/manager-common';
import { kyivToday } from '../onboarding/common';
import { alertMonth } from './hr-alert-action';
import { HrMetricChart, HrMetricChartPoint } from './hr-metric-chart';
import { HrSnapshots } from './hr-snapshots';
import { HR_METRIC_GROUPS, HrMetricTile, HrMetricValues, addMonths, formatMetric, lastMonth, metricUnit } from './hr-metrics-common';

const quiet = () => new HttpContext().set(SILENT_ERRORS, true);
const PERIODS = ['month', 'quarter', 'year'] as const;
const MONTHS_BACK = 36;
const DIMENSION_LIMIT = 50;

interface Head { monthStatus: string; builtAt: string | null; approximate: string[]; orgImportedAt: string | null; absencesImportedAt: string | null }
type Problem = 'filter' | 'cells' | 'forbidden' | 'notFound' | 'error';

/**
 * «HR-метрики» (TDD hr-metrics-gaps): огляд групами → один показник (динаміка, розріз, формула). Стан — в адресі. Групи без дозволу не показуються;
 * приховане через малу групу значення — слово «приховано», а не нуль. Без `reports.metrics.read` (напр. military_lead) огляд збирається з окремих показників.
 */
@Component({
  selector: 'app-hr-metrics-page',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiFormField, UiEmptyState, UiButton, HrMetricChart, HrSnapshots],
  templateUrl: './hr-metrics-page.html',
  styleUrl: './hr-metrics-page.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HrMetricsPage implements OnInit {
  private readonly api = inject(ReportsService);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly state = listState('hr-metrics', { period: 'month', m: 'staffing_rate.value' });

  protected readonly canSnapshots = this.auth.hasPermission(PERMISSIONS.hrSnapshotManage);
  protected readonly snapshots = signal(false);

  protected readonly periods = PERIODS;
  protected readonly current = kyivToday().slice(0, 7);
  protected readonly months = Array.from({ length: MONTHS_BACK }, (_, i) => addMonths(this.current, -i));
  protected readonly fmtMonth = alertMonth;

  protected readonly view = signal<'loading' | 'ready' | 'off' | 'notFound' | 'noScope' | 'error'>('loading');
  protected readonly catalog = signal<HrMetricCatalogDto | null>(null);
  protected readonly head = signal<Head | null>(null);
  /** Значення «разом» за показником; показника без значень тут немає. */
  protected readonly totals = signal<Record<string, HrMetricValues>>({});
  protected readonly enterprises = signal<HrMetricDimensionValueDto[]>([]);
  protected readonly departments = signal<HrMetricDimensionValueDto[]>([]);
  protected readonly search = signal('');
  protected readonly manyDepartments = signal(false);

  protected readonly detail = signal<HrMetricValuesResult | null>(null);
  protected readonly points = signal<HrMetricChartPoint[]>([]);
  protected readonly detailState = signal<'loading' | 'ready' | Problem>('loading');
  private seq = 0;
  private detailSeq = 0;
  private searchSeq = 0;

  protected readonly period = computed(() => ((PERIODS as readonly string[]).includes(this.state.v('period')) ? this.state.v('period') : 'month'));
  protected readonly anchor = computed(() => (/^\d{4}-(0[1-9]|1[0-2])$/.test(this.state.v('month')) && this.state.v('month') <= this.current ? this.state.v('month') : this.current));
  /** Місяці для вибору: адреса може вказувати на давніший за список. */
  protected readonly anchors = computed(() => (this.months.includes(this.anchor()) ? this.months : [...this.months, this.anchor()]));
  protected readonly minGroup = computed(() => num(this.catalog()?.minGroup ?? 5));

  private readonly available = computed(() => new Map((this.catalog()?.metrics ?? []).filter((m) => m.available).map((m) => [m.code, m])));

  /** Групи, де є хоча б один дозволений показник; `off` — дозвіл є, але за цим фільтром сервер значень не дає. */
  protected readonly groups = computed(() => HR_METRIC_GROUPS.map((g) => {
    const tiles = g.tiles.filter((t) => this.available().has(t.metric) && (t.metric !== 'turnover' || t.comp === 'total' || this.available().has('exit_reasons')));
    // Види плинності приходять чутливою секцією: без неї в `turnover` лишається тільки загальна складова.
    const shown = tiles.filter((t) => this.totals()[t.metric] !== undefined && (t.metric !== 'turnover' || t.comp === 'total' || this.value(t) !== undefined));
    return { key: g.key, allowed: tiles.length > 0, tiles: shown, off: shown.length === 0, partial: shown.length < tiles.length };
  }).filter((g) => g.allowed));

  /** Обраний показник: з адреси, якщо доступний, інакше перший доступний. */
  protected readonly selected = computed<{ def: HrMetricDefinitionDto; comp: string } | null>(() => {
    const [code, comp] = this.state.v('m').split('.');
    const def = this.available().get(code);
    if (def?.components.includes(comp)) return { def, comp };
    const first = HR_METRIC_GROUPS.flatMap((g) => g.tiles).find((t) => this.available().has(t.metric));
    return first ? { def: this.available().get(first.metric)!, comp: first.comp } : null;
  });
  protected readonly cut = computed(() => {
    const cuts = this.selected()?.def.cuts ?? ['none'];
    const wanted = this.state.v('cut');
    if (wanted && cuts.includes(wanted)) return wanted;
    return cuts.includes('department') ? 'department' : cuts.includes('enterprise') ? 'enterprise' : 'none';
  });
  /** Складові таблиці: сталі з каталогу (лише ті, що є у відповіді), далі коди причин. */
  protected readonly columns = computed(() => {
    const d = this.detail();
    if (!d) return [];
    const present = new Set([...Object.keys(d.total.values), ...d.cells.flatMap((c) => Object.keys(c.values))]);
    const fixed = (this.available().get(d.metric)?.components ?? []).filter((c) => present.has(c));
    const coded = Object.keys(d.componentLabels ?? {}).filter((c) => present.has(c) && !fixed.includes(c));
    return [...fixed, ...coded];
  });
  /** Причини «разом»: кількість і частка всіх звільнень, від більшої до меншої; приховані — в кінці. */
  protected readonly coded = computed(() => {
    const d = this.detail();
    if (!d || d.metric !== 'exit_reasons') return [];
    const all = num(d.total.values['exits']?.value);
    return Object.entries(d.componentLabels ?? {}).filter(([k]) => d.total.values[k])
      .map(([key, label]) => ({ key, label, value: d.total.values[key], share: d.total.values[key].value != null && all > 0 ? (num(d.total.values[key].value) / all) * 100 : null }))
      .sort((a, b) => (b.share ?? -1) - (a.share ?? -1) || a.label.localeCompare(b.label, 'uk'));
  });
  protected readonly threshold = computed(() => {
    const s = this.selected();
    return s?.def.code === 'staffing_rate' && s.comp === 'value' ? num(this.catalog()?.staffingMinPct) : null;
  });
  protected readonly hasPoints = computed(() => this.points().some((p) => p.value !== null || p.suppressed));

  ngOnInit(): void { void this.start(); }

  protected async start(): Promise<void> {
    this.view.set('loading');
    try {
      this.catalog.set(await firstValueFrom(this.api.getHrMetricCatalog({}, quiet())));
    } catch (e) {
      this.view.set(this.status(e) === 404 ? 'off' : 'error');
      return;
    }
    const list = async (kind: string) => { try { return await firstValueFrom(this.api.listHrMetricDimensionValues({ kind }, quiet())); } catch { return []; } };
    void list('enterprise').then((r) => this.enterprises.set(r));
    void list('department').then((r) => { this.departments.set(r); this.manyDepartments.set(r.length >= DIMENSION_LIMIT); });
    await this.load();
  }

  protected async load(): Promise<void> {
    const at = ++this.seq;
    this.view.set('loading');
    const p = { period: this.period(), anchor: this.anchor(), departmentId: this.state.v('departmentId') || undefined, enterpriseId: this.state.v('enterpriseId') || undefined };
    try {
      const r = this.auth.hasPermission(PERMISSIONS.hrMetricsRead) ? this.fromSummary(await firstValueFrom(this.api.getHrMetricSummary(p, quiet()))) : await this.fromValues(p);
      if (at !== this.seq) return;
      this.totals.set(r.totals);
      this.head.set(r.head);
      this.view.set('ready');
      void this.loadDetail();
    } catch (e) {
      if (at !== this.seq) return;
      // Відмова: числа попередньої області не лишаються на екрані.
      this.totals.set({}); this.head.set(null); this.detail.set(null); this.points.set([]);
      // 404 без фільтрів: сама роль не охоплює жодного підприємства, скидати нічого.
      this.view.set(this.status(e) !== 404 ? 'error' : p.departmentId || p.enterpriseId ? 'notFound' : 'noScope');
    }
  }

  private fromSummary(s: HrMetricSummaryDto): { totals: Record<string, HrMetricValues>; head: Head } {
    const totals: Record<string, HrMetricValues> = { ...(s.workforce ?? {}) };
    for (const [k, v] of Object.entries(s.exits ?? {})) totals[k] = { ...(totals[k] ?? {}), ...v };
    if (s.absence) totals['absence'] = s.absence;
    if (s.absentRates) totals['absent_rates'] = s.absentRates;
    if (s.overtime) totals['overtime'] = s.overtime;
    if (s.military) totals['military'] = s.military;
    return { totals, head: { monthStatus: s.monthStatus, builtAt: s.builtAt, approximate: s.approximate, orgImportedAt: s.sources?.orgImportedAt ?? null, absencesImportedAt: s.sources?.absencesImportedAt ?? null } };
  }

  private async fromValues(p: { period: string; anchor: string; departmentId?: string; enterpriseId?: string }): Promise<{ totals: Record<string, HrMetricValues>; head: Head | null }> {
    const totals: Record<string, HrMetricValues> = {};
    let head: Head | null = null;
    await Promise.all([...this.available().keys()].map(async (metric) => {
      try {
        const r = await firstValueFrom(this.api.getHrMetricValues({ ...p, metric, cut: 'none' }, quiet()));
        totals[metric] = r.total.values;
        head = { monthStatus: r.monthStatus, builtAt: r.builtAt, approximate: r.approximate, orgImportedAt: null, absencesImportedAt: null };
      } catch (e) {
        if (this.status(e) !== 400) throw e;
      }
    }));
    return { totals, head };
  }

  protected async loadDetail(): Promise<void> {
    const at = ++this.detailSeq;
    const s = this.selected();
    this.detail.set(null); this.points.set([]);
    if (!s) return;
    this.detailState.set('loading');
    const filters = { departmentId: this.state.v('departmentId') || undefined, enterpriseId: this.state.v('enterpriseId') || undefined };
    if ((filters.departmentId && !s.def.filters.includes('departmentId')) || (filters.enterpriseId && !s.def.filters.includes('enterpriseId'))) { this.detailState.set('filter'); return; }
    const to = lastMonth(this.period(), this.anchor(), this.current);
    try {
      const [values, series] = await Promise.all([
        firstValueFrom(this.api.getHrMetricValues({ metric: s.def.code, period: this.period(), anchor: this.anchor(), cut: this.cut(), ...filters }, quiet())),
        firstValueFrom(this.api.getHrMetricSeries({ metric: s.def.code, from: addMonths(to, -11), to, ...filters }, quiet())),
      ]);
      if (at !== this.detailSeq) return;
      // Види плинності сервер віддає лише з фільтром підрозділу: з іншим фільтром показник відсутній, а не порожній.
      if (s.def.code === 'turnover' && s.comp !== 'total' && filters.enterpriseId && !(s.comp in values.total.values)) { this.detailState.set('filter'); return; }
      this.detail.set(values);
      this.points.set(series.points.map((x) => {
        const v = x.values[s.comp];
        return { month: x.month, suppressed: v?.suppressed ?? false, value: v?.value == null ? null : num(v.value) };
      }));
      this.detailState.set('ready');
    } catch (e) {
      if (at !== this.detailSeq) return;
      const code = e instanceof HttpErrorResponse ? (e.error as { code?: string } | null)?.code : undefined;
      const status = this.status(e);
      this.detailState.set(code === 'hr_metric_filter_not_allowed' ? 'filter' : code === 'hr_metric_too_many_cells' ? 'cells' : status === 403 ? 'forbidden' : status === 404 ? 'notFound' : 'error');
    }
  }

  protected setFilter(name: 'period' | 'month' | 'enterpriseId' | 'departmentId', value: string): void {
    void this.state.set({ [name]: name === 'month' && value === this.current ? '' : value });
    void this.load();
  }

  protected clearFilters(): void { void this.state.set({ enterpriseId: '', departmentId: '' }); void this.load(); }

  /** Деталі — нижче плиток: після вибору прокручуємо до них, інакше зміни не видно. */
  protected pick(t: HrMetricTile): void {
    void this.state.set({ m: `${t.metric}.${t.comp}` });
    void this.loadDetail();
    this.host.nativeElement.querySelector('[data-test="metric-detail"]')?.scrollIntoView?.({ block: 'start', behavior: 'smooth' });
  }

  protected setComp(comp: string): void { void this.state.set({ m: `${this.selected()!.def.code}.${comp}` }); void this.loadDetail(); }

  protected setCut(cut: string): void { void this.state.set({ cut }); void this.loadDetail(); }

  protected async findDepartments(q: string): Promise<void> {
    this.search.set(q);
    const at = ++this.searchSeq;
    try {
      const r = await firstValueFrom(this.api.listHrMetricDimensionValues({ kind: 'department', q: q.trim() || undefined }, quiet()));
      if (at === this.searchSeq) this.departments.set(r);
    } catch { /* лишається попередній список */ }
  }

  protected value(t: HrMetricTile): SuppressedValueDto | undefined { return this.totals()[t.metric]?.[t.comp]; }

  protected isSelected(t: HrMetricTile): boolean { const s = this.selected(); return s?.def.code === t.metric && s.comp === t.comp; }

  protected hasDepartment(id: string): boolean { return this.departments().some((d) => d.key === id); }
  protected hasEnterprise(id: string): boolean { return this.enterprises().some((d) => d.key === id); }
  protected indent(d: HrMetricDimensionValueDto): string { return '\u00a0\u00a0'.repeat(num(d.depth)) + d.label; }

  protected text(v: SuppressedValueDto | undefined, metric: string, comp: string): string {
    return v?.suppressed ? this.i18n.translate('reports.hrMetrics.hidden') : formatMetric(v?.value, metricUnit(metric, comp));
  }

  protected unit(metric: string, comp: string) { return metricUnit(metric, comp); }
  protected pct(v: number | null): string { return formatMetric(v, 'pct'); }

  protected label(metric: string, comp: string): string {
    const dynamic = this.detail()?.metric === metric ? this.detail()?.componentLabels?.[comp] : undefined;
    return dynamic ?? this.i18n.translate(`reports.hrMetrics.comp.${metric}.${comp}`);
  }

  /** Підпис плитки: чисельник, знаменник і пороги; прихована складова — словом. */
  protected sub(t: HrMetricTile): string {
    const v = this.totals()[t.metric] ?? {};
    const c = this.catalog();
    // Квота вибраних підприємств: одна — показуємо її відсоток, різні — словами.
    const quota = v['quota_pct'];
    const key = t.sub === 'quotaLeft' && quota && quota.value === null ? 'quotaLeftOwn' : t.sub;
    return this.i18n.translate(`reports.hrMetrics.sub.${key}`, {
      ...Object.fromEntries((t.needs ?? []).map((n) => [n, this.text(v[n], t.metric, n)])),
      early: num(c?.earlyLeaveDays), earlyLong: num(c?.earlyLeaveDaysLong), minPct: num(c?.staffingMinPct), quotaPct: num(quota?.value ?? c?.militaryQuotaPct),
    });
  }

  protected approximate(codes: string[]): string { return codes.map((c) => this.i18n.translate(`reports.hrMetrics.approximate.${c}`)).join('; '); }

  private status(e: unknown): number { return e instanceof HttpErrorResponse ? e.status : 0; }
}
