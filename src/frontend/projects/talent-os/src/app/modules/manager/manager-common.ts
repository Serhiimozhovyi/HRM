import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { AbsenceFreshnessDto, InboxDto, ManagerCabinetService, ScopeDto, SectionFlagsDto } from 'api';
import { Observable, firstValueFrom, shareReplay, tap } from 'rxjs';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';

/** API віддає числа як `number | string`; для відображення й порівнянь. */
export const num = (v: number | string | null | undefined): number => (v == null ? 0 : Number(v));

/** Запит без toast: помилку (404 — кабінет вимкнено) показує сам екран. */
export const quiet = (): HttpContext => new HttpContext().set(SILENT_ERRORS, true);

const nf1 = new Intl.NumberFormat('uk-UA', { minimumFractionDigits: 1, maximumFractionDigits: 1 });
const nf2 = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 });
const nf0 = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 0 });

/** Значення задане (не null/undefined). */
export const has = (v: unknown): boolean => v !== null && v !== undefined;

/** Відсоток з одним знаком; `null` (план 0) — «—». */
export const pct = (v: number | string | null | undefined): string => (v == null ? '—' : `${nf1.format(num(v))}%`);
export const years = (v: number | string | null | undefined): string => (v == null ? '—' : nf1.format(num(v)));
export const rate = (v: number | string | null | undefined): string => nf2.format(num(v));
export const int = (v: number | string | null | undefined): string => nf0.format(num(v));
export const signed = (v: number | string | null | undefined): string => {
  const n = num(v);
  return n > 0 ? `+${nf2.format(n)}` : nf2.format(n);
};

/** Київська дата `YYYY-MM-DD` (для групування строків вхідних). */
export function kyivToday(now: Date = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

export function addDays(ymd: string, days: number): string {
  const d = new Date(`${ymd}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

/**
 * Область кабінету: `/manager/scope` (підрозділи для перемикача, дата імпорту, розділи). Завантажується один раз.
 * 404 (тогл `manager-cabinet` вимкнено) — `off`; 403 лишає guard-у. Обраний підрозділ спільний для всіх сторінок кабінету.
 */
@Injectable({ providedIn: 'root' })
export class ManagerScope {
  /** Людина, обрана в пошуку Ctrl+K: «Команда» відкривається одразу відфільтрованою за нею. */
  readonly findPerson = signal<{ name: string } | null>(null);
  private readonly api = inject(ManagerCabinetService);

  readonly scope = signal<ScopeDto | null>(null);
  readonly off = signal(false);
  readonly failed = signal(false);
  readonly loaded = signal(false);
  /** Обраний підрозділ; `null` — уся область. */
  readonly departmentId = signal<string | null>(null);

  readonly sections = computed<SectionFlagsDto>(() => this.scope()?.sections ?? { vacancies: false, newcomers: false, team: false, turnover: false, absences: false });
  readonly rootName = computed(() => {
    const s = this.scope();
    const id = this.departmentId();
    return s && id ? (s.roots.find((r) => r.id === id)?.name ?? null) : null;
  });

  /** Давність відсутностей з `/scope` (окремо від оргструктури). */
  readonly absenceFreshness = computed<AbsenceFreshnessDto | null>(() => this.scope()?.dataFreshness.absences ?? null);

  private pending: Promise<void> | null = null;

  load(): Promise<void> {
    this.pending ??= this.fetch();
    return this.pending;
  }

  /** Скидає стан (вихід, зміна користувача, повтор після помилки). */
  clear(): void {
    this.scope.set(null);
    this.off.set(false);
    this.failed.set(false);
    this.loaded.set(false);
    this.departmentId.set(null);
    this.pending = null;
  }

  select(id: string | null): void {
    this.departmentId.set(id || null);
  }

  private async fetch(): Promise<void> {
    try {
      const s = await firstValueFrom(this.api.getManagerScope({}, quiet()));
      this.scope.set(s);
      this.departmentId.set(s.defaultDepartmentId ?? null);
      this.off.set(false);
      this.failed.set(false);
    } catch (e) {
      const notFound = e instanceof HttpErrorResponse && e.status === 404;
      this.off.set(notFound);
      this.failed.set(!notFound);
      if (!notFound) this.pending = null;
    }
    this.loaded.set(true);
  }
}

/**
 * Лічильник «Вхідні» в меню й спільне читання вхідних без фільтра: меню, головна (черга й плитки керівника) ділять один запит,
 * поки він у польоті (S2). Оновлюється при зміні маршруту (без опитування); 404 — кабінет вимкнено, пункт неактивний.
 */
@Injectable({ providedIn: 'root' })
export class ManagerInbox {
  private readonly api = inject(ManagerCabinetService);
  readonly total = signal<number | null>(null);
  readonly overdue = signal(0);
  readonly off = signal(false);
  private inflight: Observable<InboxDto> | null = null;

  /** Вхідні без фільтра; одночасні виклики отримують ту саму відповідь, лічильники оновлюються один раз. */
  read(): Observable<InboxDto> {
    this.inflight ??= this.api.getManagerInbox({}, quiet()).pipe(
      tap({
        next: (r) => { this.total.set(num(r.total)); this.overdue.set(num(r.overdueTotal)); this.off.set(false); },
        error: (e) => { if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); },
        finalize: () => { this.inflight = null; },
      }),
      shareReplay({ bufferSize: 1, refCount: false }),
    );
    return this.inflight;
  }

  async refresh(): Promise<void> {
    try { await firstValueFrom(this.read()); } catch { /* 404 — off; інше лишає попередні числа */ }
  }

  clear(): void {
    this.total.set(null);
    this.overdue.set(0);
    this.off.set(false);
  }
}

/** Спільні стилі екранів кабінету. */
export const MANAGER_STYLES = `
  .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; min-width: 0; }
  .card h2 { font-size: 14px; font-weight: 600; margin: 0; display: flex; align-items: baseline; gap: 8px; }
  .card h2 .sp { flex: 1; }
  .card h2 a { font-size: 12px; font-weight: 500; color: var(--ui-acc); }
  .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(230px, 1fr)); gap: 12px; margin-bottom: 12px; }
  .tile { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 4px; }
  .tile small { color: var(--ui-mute); font-size: 12px; cursor: help; }
  .tile b { font-size: 24px; letter-spacing: -0.01em; font-weight: 700; }
  .tile em { font-style: normal; font-size: 12px; color: var(--ui-mute); }
  .tile em.bad, .bad { color: var(--ui-bad); }
  .tile em.ok, .ok { color: var(--ui-ok); }
  .tile em.warn, .warn { color: var(--ui-warn); }
  .grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; align-items: start; margin-bottom: 12px; }
  .stack { display: flex; flex-direction: column; gap: 12px; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .grow { flex: 1; }
  .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; white-space: nowrap; }
  .chip.bad { background: var(--ui-bad-2); color: var(--ui-bad); }
  .chip.warn { background: var(--ui-warn-2); color: var(--ui-warn); }
  .mute { color: var(--ui-mute); }
  .small { font-size: 12px; }
  .mono { font-family: var(--ui-mono); }
  .filters { display: flex; gap: 12px; align-items: flex-end; flex-wrap: wrap; margin-bottom: 12px; }
  .filters ui-form-field { min-width: 220px; }
  .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; }
  table.t { width: 100%; border-collapse: collapse; font-size: 13px; }
  table.t.fixed { table-layout: fixed; }
  table.t th { text-align: left; font-weight: 500; color: var(--ui-mute); font-size: 12px; padding: 6px 8px; border-bottom: 1px solid var(--ui-line); }
  table.t td { padding: 7px 8px; border-bottom: 1px solid var(--ui-line); vertical-align: middle; }
  table.t tr.low td { background: var(--ui-warn-2); }
  table.t td.num, table.t th.num { text-align: right; font-family: var(--ui-mono); white-space: nowrap; }
  table.t a { color: var(--ui-ink); font-weight: 500; text-decoration: none; }
  table.t a:hover { text-decoration: underline; }
  table.t a:hover { color: var(--ui-acc); }
  .funnel { display: flex; gap: 4px; flex-wrap: wrap; }
  .funnel span { font-size: 11px; background: var(--ui-bg-3); border-radius: 4px; padding: 1px 6px; white-space: nowrap; }
  .funnel span.has { background: var(--ui-acc-2); color: var(--ui-acc); }
  .linkbtn { border: 0; background: none; color: var(--ui-acc); cursor: pointer; font: 500 12px var(--ui-sans); padding: 0; }
`;

/** Види відсутності (коди API) у порядку легенди; колір — змінна для CSS (`--abs-<код>`). */
export const ABSENCE_KINDS = ['annual_leave', 'unpaid_leave', 'sick_leave', 'maternity_leave', 'other'] as const;
export const absenceKind = (kind: string): string => ((ABSENCE_KINDS as readonly string[]).includes(kind) ? kind : 'other');

/** Кольори видів відсутності й спільні стилі позначок (календар, легенда, «Команда»). */
export const ABSENCE_STYLES = `
  .k-annual_leave { --abs: #4f46e5; } .k-unpaid_leave { --abs: #b45309; } .k-sick_leave { --abs: #dc2626; }
  .k-maternity_leave { --abs: #7c3aed; } .k-other { --abs: #71717a; }
  .dot { display: inline-block; width: 10px; height: 10px; border-radius: 3px; background: var(--abs); margin-right: 6px; vertical-align: -1px; }
  .dot.planned { background: repeating-linear-gradient(45deg, var(--abs) 0 2px, #fff 2px 4px); outline: 1px solid var(--abs); outline-offset: -1px; }
  .fresh { font-size: 12px; color: var(--ui-mute); margin: 0; }
  .fresh.stale { color: var(--ui-warn); background: var(--ui-warn-2); border: 1px solid var(--ui-warn); border-radius: var(--ui-r); padding: 6px 10px; }
`;
