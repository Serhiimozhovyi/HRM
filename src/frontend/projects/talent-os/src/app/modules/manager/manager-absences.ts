import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AbsenceConflictDto, AbsenceRowDto, AbsencesDto, ManagerCabinetService, TeamDepartmentDto } from 'api';
import { UiEmptyState, UiFormField } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { AbsenceFreshness } from './manager-absence-parts';
import { ABSENCE_KINDS, ABSENCE_STYLES, MANAGER_STYLES, ManagerScope, absenceKind, addDays, has, int, kyivToday, num, quiet, rate } from './manager-common';

/** Одна смуга в сітці: колонки (з 0) і ознаки. */
interface Bar { kind: string; planned: boolean; start: number; end: number; title: string }
interface GridRow {
  row: AbsenceRowDto;
  bars: Bar[];
  /** Індекси днів, конфліктних для групи (підрозділ + посада) цієї людини. */
  conflictDays: ReadonlySet<number>;
  conflictTip: string;
  firstInDepartment: boolean;
}
interface Day { ymd: string; n: number; weekend: boolean; today: boolean; month: number; conflict: boolean; tip: string }
interface DepartmentOption { id: string; name: string; label: string }

const MAX_SPAN_MONTHS = 3;
const DAY_MS = 86_400_000;

/** Індекс дня відносно початку періоду. */
const dayIndex = (from: string, ymd: string): number => Math.round((Date.parse(`${ymd}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / DAY_MS);
const monthStart = (ymd: string): string => `${ymd.slice(0, 7)}-01`;
const shiftMonth = (ymd: string, delta: number): string => {
  const d = new Date(`${monthStart(ymd)}T12:00:00Z`);
  d.setUTCMonth(d.getUTCMonth() + delta);
  return d.toISOString().slice(0, 10);
};
const monthEnd = (start: string, months: number): string => addDays(shiftMonth(start, months), -1);

/**
 * «Відсутності» (`/manager/absences`): календар по людях (рядок — людина, стовпець — день, до 93 днів), види кольором, планові
 * штрихуванням, конфліктні дні підсвічено з поясненням, залишок щорічної відпустки з сигналом «невикористана», давність імпорту.
 */
@Component({
  selector: 'app-manager-absences',
  imports: [TranslocoPipe, UiEmptyState, UiFormField, AbsenceFreshness, KyivDatePipe],
  template: `
    <div class="filters">
      <ui-form-field #dp [label]="'manager.absences.department' | transloco">
        <select [id]="dp.controlId" (change)="selectDepartment($any($event.target).value)" data-test="absence-department">
          <option value="" [selected]="nodeId() === null">{{ 'manager.absences.allDepartments' | transloco }}</option>
          @for (d of departmentOptions(); track d.id) {
            <option [value]="d.id" [selected]="nodeId() === d.id">{{ d.label }}</option>
          }
        </select>
      </ui-form-field>
      <div class="row nav">
        <button type="button" class="btn" (click)="shift(-1)" [attr.aria-label]="'manager.absences.prev' | transloco" data-test="month-prev">‹</button>
        <strong class="range" data-test="range">{{ 'manager.absences.range' | transloco: { from: (from() | kyivDate), to: (to() | kyivDate) } }}</strong>
        <button type="button" class="btn" (click)="shift(1)" [attr.aria-label]="'manager.absences.next' | transloco" data-test="month-next">›</button>
        <button type="button" class="btn" (click)="goToday()" data-test="month-today">{{ 'manager.absences.today' | transloco }}</button>
      </div>
      <ui-form-field #sp [label]="'manager.absences.span' | transloco">
        <select [id]="sp.controlId" (change)="setSpan($any($event.target).value)" data-test="absence-span">
          @for (m of spans; track m) { <option [value]="m" [selected]="span() === m">{{ 'manager.absences.months' | transloco: { n: m } }}</option> }
        </select>
      </ui-form-field>
    </div>

    <app-absence-freshness [freshness]="data()?.freshness ?? null" />

    @if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="absences-failed" />
    } @else if (data(); as d) {
      @if (!d.hasData) {
        <ui-empty-state icon="info" [title]="'manager.tiles.presence.label' | transloco" [description]="d.emptyStateMessage || ('manager.absenceFresh.none' | transloco)" data-test="absences-empty" />
      } @else {
        <section class="card conflicts" data-test="conflicts">
          <h2>{{ 'manager.absences.conflictsTitle' | transloco }}<span class="chip" [class.bad]="d.conflicts.length > 0">{{ d.conflicts.length }}</span></h2>
          @if (d.conflicts.length === 0) { <p class="mute small">{{ 'manager.absences.conflictsNone' | transloco }}</p> }
          @else {
            <ul>
              @for (c of d.conflicts; track $index) {
                <li data-test="conflict-item">{{ conflictText(c) }}</li>
              }
            </ul>
          }
        </section>

        <section class="card" data-test="absence-calendar">
          <div class="legend" data-test="legend" [attr.aria-label]="'manager.absences.legend' | transloco">
            @for (k of kinds; track k) { <span [class]="'k-' + k"><i class="dot"></i>{{ 'manager.absenceKind.' + k | transloco }}</span> }
            <span class="k-other"><i class="dot planned"></i>{{ 'manager.absences.legendPlanned' | transloco }}</span>
            <span><i class="sw conflict"></i>{{ 'manager.absences.legendConflict' | transloco }}</span>
            <span><i class="sw weekend"></i>{{ 'manager.absences.legendWeekend' | transloco }}</span>
          </div>

          @if (d.balanceAsOf || warnCount() > 0) {
            <p class="mute small" data-test="balance-note">
              @if (warnCount() > 0) { <span class="warn" data-test="balance-warn-count">{{ 'manager.absences.balanceWarnCount' | transloco: { days: int(d.balanceWarnDays), n: warnCount() } }}</span> }
              @if (d.balanceAsOf) { · {{ 'manager.absences.balanceAsOf' | transloco: { date: (d.balanceAsOf | kyivDate) } }} }
            </p>
          }

          @if (rows().length === 0) {
            <p class="mute" data-test="absences-none">{{ 'manager.absences.empty' | transloco }}</p>
          } @else {
            <div class="scroll" role="table" [attr.aria-label]="'manager.absences.grid' | transloco" data-test="absence-grid">
              <div class="gr head" role="row" [style.--days]="days().length">
                <div class="c-name sticky" role="columnheader">{{ 'manager.absences.people' | transloco }}</div>
                <div class="c-bal sticky2" role="columnheader">{{ 'manager.absences.balance' | transloco }}</div>
                @for (day of days(); track day.ymd; let i = $index) {
                  <div class="day" role="columnheader" [style.grid-column]="i + 3" [class.weekend]="day.weekend" [class.today]="day.today" [class.conflict]="day.conflict"
                       [class.mstart]="day.n === 1" [attr.title]="day.tip || null" [attr.data-conflict]="day.conflict ? 'true' : null" data-test="day-head">{{ day.n }}</div>
                }
              </div>
              @for (g of rows(); track g.row.personId) {
                @if (g.firstInDepartment) { <div class="dept" role="row">{{ g.row.departmentName }}</div> }
                <div class="gr" role="row" [style.--days]="days().length" data-test="absence-row">
                  <div class="c-name sticky" role="cell"><b data-test="absence-name">{{ g.row.fullName }}</b><span class="mute small">{{ g.row.positionName }}</span></div>
                  <div class="c-bal sticky2" role="cell" [class.warn]="g.row.balanceWarn" [attr.title]="g.row.balanceWarn ? ('manager.absences.balanceWarn' | transloco: { n: rate(g.row.annualDaysLeft), warn: int(d.balanceWarnDays) }) : null"
                       [attr.data-warn]="g.row.balanceWarn" data-test="absence-balance">
                    {{ has(g.row.annualDaysLeft) ? rate(g.row.annualDaysLeft) : '—' }}
                    @if (g.row.balanceWarn) { <span class="chip warn" data-test="balance-flag">!</span> }
                  </div>
                  @for (day of days(); track day.ymd; let i = $index) {
                    <div class="cell" role="cell" [style.grid-column]="i + 3" [class.weekend]="day.weekend" [class.today]="day.today" [class.mstart]="day.n === 1"
                         [class.conflict]="g.conflictDays.has(i)" [attr.title]="g.conflictDays.has(i) ? g.conflictTip : null"
                         [attr.data-conflict]="g.conflictDays.has(i) ? 'true' : null"></div>
                  }
                  @for (b of g.bars; track $index) {
                    <div class="bar" [class]="'bar k-' + b.kind" [class.planned]="b.planned" role="img" [attr.aria-label]="b.title" [attr.title]="b.title"
                         [style.grid-column]="(b.start + 3) + ' / ' + (b.end + 4)" [attr.data-kind]="b.kind" [attr.data-planned]="b.planned" data-test="absence-bar"></div>
                  }
                </div>
              }
            </div>
            @if (d.truncated) {
              <p class="notice" data-test="absences-truncated">{{ 'manager.absences.truncated' | transloco: { shown: rows().length, total: int(d.peopleTotal) } }}</p>
            }
          }
        </section>
      }
    }
  `,
  styles: `${MANAGER_STYLES}${ABSENCE_STYLES}
    .nav { gap: 6px; padding-bottom: 2px; }
    .range { min-width: 190px; text-align: center; }
    .btn { border: 1px solid var(--ui-line-2); background: var(--ui-bg); border-radius: var(--ui-r); padding: 6px 10px; font: 500 13px var(--ui-sans); cursor: pointer; color: var(--ui-ink); }
    .conflicts { margin-bottom: 12px; }
    .conflicts ul { margin: 0; padding-left: 18px; color: var(--ui-bad); }
    .legend { display: flex; gap: 14px; flex-wrap: wrap; font-size: 12px; color: var(--ui-ink-2); }
    .sw { display: inline-block; width: 10px; height: 10px; border-radius: 3px; margin-right: 6px; border: 1px solid var(--ui-line-2); }
    .sw.conflict { background: var(--ui-bad-2); border-color: var(--ui-bad); }
    .sw.weekend { background: var(--ui-bg-3); }
    .scroll { overflow-x: auto; border: 1px solid var(--ui-line); border-radius: var(--ui-r); }
    .gr { display: grid; grid-template-columns: 210px 96px repeat(var(--days), 24px); grid-auto-rows: 38px; align-items: stretch; width: max-content; min-width: 100%; position: relative; }
    .gr > * { grid-row: 1; }
    .head { position: sticky; top: 0; background: var(--ui-bg-2); z-index: 3; font-size: 11px; color: var(--ui-mute); border-bottom: 1px solid var(--ui-line); }
    .c-name, .c-bal { padding: 2px 8px; display: flex; flex-direction: column; justify-content: center; background: var(--ui-bg); border-bottom: 1px solid var(--ui-line); font-size: 12px; min-width: 0; }
    .c-name { grid-column: 1; }
    .c-bal { grid-column: 2; font-family: var(--ui-mono); flex-direction: row; justify-content: flex-end; gap: 4px; align-items: center; }
    .head .c-name, .head .c-bal { background: var(--ui-bg-2); font-family: var(--ui-sans); font-weight: 500; flex-direction: row; align-items: center; }
    .c-bal.warn { color: var(--ui-warn); background: var(--ui-warn-2); font-weight: 600; }
    .c-name b { font-weight: 500; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; line-height: 1.3; }
    .c-name .small { line-height: 1.2; font-size: 11px; }
    .sticky { position: sticky; left: 0; z-index: 2; }
    .sticky2 { white-space: nowrap; position: sticky; left: 210px; z-index: 2; border-right: 1px solid var(--ui-line); }
    .day, .cell { border-bottom: 1px solid var(--ui-line); border-left: 1px solid transparent; }
    .day { display: flex; align-items: center; justify-content: center; }
    .day.mstart, .cell.mstart { border-left-color: var(--ui-line-2); }
    .weekend { background: var(--ui-bg-3); }
    .today { box-shadow: inset 2px 0 0 var(--ui-acc); }
    .conflict { background: var(--ui-bad-2); }
    .day.conflict { color: var(--ui-bad); font-weight: 700; box-shadow: inset 0 -2px 0 var(--ui-bad); }
    .cell.conflict { box-shadow: inset 0 0 0 1px rgba(220, 38, 38, .25); cursor: help; }
    .bar { background: var(--abs); border-radius: 4px; margin: 9px 1px; z-index: 1; opacity: .9; }
    .bar.planned { background: repeating-linear-gradient(45deg, var(--abs) 0 3px, #fff 3px 6px); border: 1px solid var(--abs); opacity: 1; margin: 11px 1px; z-index: 0; }
    .dept { grid-column: 1 / -1; background: var(--ui-bg-2); font-size: 12px; font-weight: 600; padding: 4px 8px; border-bottom: 1px solid var(--ui-line); position: sticky; left: 0; width: 100%; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerAbsences {
  private readonly api = inject(ManagerCabinetService);
  private readonly i18n = inject(TranslocoService);
  private readonly auth = inject(AuthService);
  private readonly scope = inject(ManagerScope);
  protected readonly kinds = ABSENCE_KINDS;
  protected readonly spans = Array.from({ length: MAX_SPAN_MONTHS }, (_, i) => i + 1);
  protected readonly int = int;
  protected readonly has = has;
  protected readonly rate = rate;

  /** Початок періоду (перше число місяця) і тривалість у місяцях. */
  protected readonly from = signal(monthStart(kyivToday()));
  protected readonly span = signal(1);
  protected readonly to = computed(() => monthEnd(this.from(), this.span()));
  protected readonly nodeId = signal<string | null>(null);
  protected readonly data = signal<AbsencesDto | null>(null);
  protected readonly failed = signal(false);
  private readonly tree = signal<TeamDepartmentDto[]>([]);
  private seq = 0;

  /** Підрозділи для вибору: дерево з «Команди» (за дозволом), інакше підрозділи з рядків календаря. */
  protected readonly departmentOptions = computed<DepartmentOption[]>(() => {
    const all = this.tree();
    if (all.length === 0) {
      const seen = new Map<string, string>();
      for (const r of this.data()?.rows ?? []) seen.set(r.departmentId, r.departmentName);
      return [...seen].map(([id, name]) => ({ id, name, label: name })).sort((a, b) => a.name.localeCompare(b.name, 'uk'));
    }
    const ids = new Set(all.map((d) => d.id));
    const byParent = new Map<string | null, TeamDepartmentDto[]>();
    for (const d of all) {
      const key = d.parentId && ids.has(d.parentId) ? d.parentId : null;
      byParent.set(key, [...(byParent.get(key) ?? []), d]);
    }
    const out: DepartmentOption[] = [];
    const walk = (parent: string | null, depth: number) => {
      for (const d of [...(byParent.get(parent) ?? [])].sort((a, b) => a.name.localeCompare(b.name, 'uk'))) {
        out.push({ id: d.id, name: d.name, label: '\u00a0\u00a0'.repeat(depth) + d.name });
        walk(d.id, depth + 1);
      }
    };
    walk(null, 0);
    return out;
  });

  protected readonly days = computed<Day[]>(() => {
    const d = this.data();
    if (!d) return [];
    const today = kyivToday();
    const n = dayIndex(d.from, d.to) + 1;
    const conflictTips = new Map<number, string[]>();
    for (const c of d.conflicts) {
      for (let i = Math.max(0, dayIndex(d.from, c.from)); i <= Math.min(n - 1, dayIndex(d.from, c.to)); i++) {
        conflictTips.set(i, [...(conflictTips.get(i) ?? []), this.conflictTip(c)]);
      }
    }
    return Array.from({ length: Math.max(0, n) }, (_, i) => {
      const ymd = addDays(d.from, i);
      const dt = new Date(`${ymd}T12:00:00Z`);
      const wd = dt.getUTCDay();
      return { ymd, n: dt.getUTCDate(), weekend: wd === 0 || wd === 6, today: ymd === today, month: dt.getUTCMonth(), conflict: conflictTips.has(i), tip: (conflictTips.get(i) ?? []).join('\n') };
    });
  });

  protected readonly rows = computed<GridRow[]>(() => {
    const d = this.data();
    if (!d) return [];
    const n = dayIndex(d.from, d.to) + 1;
    const fmt = (ymd: string) => new Intl.DateTimeFormat('uk-UA', { timeZone: 'UTC', day: '2-digit', month: '2-digit', year: 'numeric' }).format(new Date(`${ymd}T00:00:00Z`));
    let prevDept: string | null = null;
    return d.rows.map((row) => {
      const bars: Bar[] = row.intervals
        .map((iv) => ({ iv, s: Math.max(0, dayIndex(d.from, iv.start)), e: Math.min(n - 1, dayIndex(d.from, iv.end)) }))
        .filter((x) => x.e >= x.s)
        .map(({ iv, s, e }) => {
          const kind = absenceKind(iv.kind);
          return {
            kind, planned: iv.planned, start: s, end: e,
            title: this.i18n.translate('manager.absences.tooltip', {
              kind: this.i18n.translate(`manager.absenceKind.${kind}`),
              planned: iv.planned ? ` (${this.i18n.translate('manager.absences.planned')})` : '', from: fmt(iv.start), to: fmt(iv.end),
            }),
          };
        });
      const mine = d.conflicts.filter((c) => c.departmentId === row.departmentId && c.positionName === row.positionName);
      // Клітинки рядка підсвічуємо лише в дні, коли ця людина справді відсутня (планово чи підтверджено; декрет з групи виключено сервером);
      // у шапці підсвічено всі дні конфлікту.
      const absentOn = (i: number): boolean =>
        row.intervals.some((iv) => iv.kind !== 'maternity_leave' && dayIndex(d.from, iv.start) <= i && dayIndex(d.from, iv.end) >= i);
      const conflictDays = new Set<number>();
      for (const c of mine) {
        for (let i = Math.max(0, dayIndex(d.from, c.from)); i <= Math.min(n - 1, dayIndex(d.from, c.to)); i++) if (absentOn(i)) conflictDays.add(i);
      }
      const first = row.departmentId !== prevDept;
      prevDept = row.departmentId;
      return { row, bars, conflictDays, conflictTip: mine.map((c) => this.conflictTip(c)).join('\n'), firstInDepartment: first };
    });
  });

  protected readonly warnCount = computed(() => this.data()?.rows.filter((r) => r.balanceWarn).length ?? 0);

  constructor() {
    if (this.auth.hasPermission(PERMISSIONS.managerTeamRead)) {
      effect(() => {
        const dep = this.scope.departmentId();
        untracked(() => this.loadTree(dep));
      });
    }
    effect(() => {
      this.scope.departmentId();
      untracked(() => { this.nodeId.set(null); this.load(); });
    });
  }

  protected conflictText(c: AbsenceConflictDto): string {
    const fmt = (ymd: string) => new Intl.DateTimeFormat('uk-UA', { timeZone: 'UTC', day: '2-digit', month: '2-digit', year: 'numeric' }).format(new Date(`${ymd}T00:00:00Z`));
    return this.i18n.translate('manager.absences.conflict', {
      position: c.positionName, department: c.departmentName, from: fmt(c.from), to: fmt(c.to), peak: num(c.peakAbsent), size: num(c.groupSize),
    });
  }

  private conflictTip(c: AbsenceConflictDto): string {
    return this.i18n.translate('manager.absences.conflictTip', { position: c.positionName, department: c.departmentName, peak: num(c.peakAbsent), size: num(c.groupSize) });
  }

  protected selectDepartment(id: string): void {
    this.nodeId.set(id || null);
    this.load();
  }

  protected shift(delta: number): void {
    this.from.set(shiftMonth(this.from(), delta));
    this.load();
  }

  protected goToday(): void {
    this.from.set(monthStart(kyivToday()));
    this.load();
  }

  protected setSpan(v: string): void {
    this.span.set(Math.min(MAX_SPAN_MONTHS, Math.max(1, Number(v) || 1)));
    this.load();
  }

  private loadTree(dep: string | null): void {
    this.api.getManagerTeam({ departmentId: dep ?? undefined }, quiet()).subscribe({ next: (t) => this.tree.set(t.departments), error: () => this.tree.set([]) });
  }

  private load(): void {
    const seq = ++this.seq;
    this.failed.set(false);
    this.api.getManagerAbsences({ departmentId: this.nodeId() ?? this.scope.departmentId() ?? undefined, from: this.from(), to: this.to() }, quiet()).subscribe({
      next: (r) => { if (seq === this.seq) this.data.set(r); },
      error: () => { if (seq === this.seq) { this.data.set(null); this.failed.set(true); } },
    });
  }
}
