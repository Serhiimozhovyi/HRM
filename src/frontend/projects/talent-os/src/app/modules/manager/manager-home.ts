import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import {
  DeadlinesDto, DepartmentStaffingDto, InboxDto, ManagerCabinetService, NewcomersDto, PresenceTileDto, StaffingDto, SummaryDto, VacanciesDto,
} from 'api';
import { UiEmptyState } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { AbsenceFreshness } from './manager-absence-parts';
import { DeadlineTable } from './manager-deadlines';
import { InboxItems, NewcomerTable, VacancyTable } from './manager-tables';
import { MANAGER_STYLES, ManagerScope, has, int, num, pct, quiet, rate, signed, years } from './manager-common';

const HOME_INBOX = 10;
const HOME_ROWS = 5;

interface StaffingRow { d: DepartmentStaffingDto; depth: number }

/** Головна кабінету: плитки (null — прихована, без вигаданих чисел), «Потребує дій», вакансії, новачки, укомплектованість. */
@Component({
  selector: 'app-manager-home',
  imports: [RouterLink, TranslocoPipe, UiEmptyState, KyivDatePipe, InboxItems, VacancyTable, NewcomerTable, DeadlineTable, AbsenceFreshness],
  template: `
    @if (summary(); as s) {
      <div class="tiles" data-test="tiles">
        @if (s.staffing; as t) {
          <div class="tile" data-test="tile-staffing">
            <small [attr.title]="'manager.tiles.staffing.hint' | transloco">{{ 'manager.tiles.staffing.label' | transloco }}</small>
            <b data-test="staffing-value">{{ rate(t.filledFte) }} / {{ rate(t.plannedRate) }}</b>
            <em [class.bad]="num(t.deviation) < 0">{{ signed(t.deviation) }} · {{ pct(t.fillPercent) }}</em>
            <em>{{ 'manager.tiles.staffing.people' | transloco: { n: int(t.people) } }}</em>
          </div>
        }
        @if (s.vacancies; as t) {
          <div class="tile" data-test="tile-vacancies">
            <small [attr.title]="'manager.tiles.vacancies.hint' | transloco">{{ 'manager.tiles.vacancies.label' | transloco }}</small>
            <b data-test="vacancies-value">{{ int(t.open) }}</b>
            <em>{{ 'manager.tiles.vacancies.rates' | transloco: { n: rate(t.ratesToClose) } }}</em>
            @if (num(t.uncoveredVacantRates) > 0) { <em class="warn" data-test="uncovered">{{ 'manager.tiles.vacancies.uncovered' | transloco: { n: rate(t.uncoveredVacantRates) } }}</em> }
            @if (has(t.averageAgeDays)) { <em>{{ 'manager.tiles.vacancies.age' | transloco: { n: years(t.averageAgeDays) } }}</em> }
            @for (b of t.olderThan; track b.days) {
              <em [class.warn]="num(b.count) > 0">{{ 'manager.tiles.vacancies.older' | transloco: { days: int(b.days), n: int(b.count) } }}</em>
            }
            <em data-test="closing">
              @if (has(t.averageClosingDays) && num(t.closedInPeriod) > 0) { {{ 'manager.tiles.vacancies.closing' | transloco: { n: years(t.averageClosingDays), m: int(t.closingMonths) } }} }
              @else { {{ 'manager.tiles.vacancies.noClosing' | transloco: { m: int(t.closingMonths) } }} }
            </em>
          </div>
        }
        @if (s.newcomers; as t) {
          <div class="tile" data-test="tile-newcomers">
            <small [attr.title]="'manager.tiles.newcomers.hint' | transloco">{{ 'manager.tiles.newcomers.label' | transloco }}</small>
            <b data-test="newcomers-value">{{ int(t.count) }}</b>
            <em [class.bad]="num(t.overdue) > 0">{{ 'manager.tiles.newcomers.overdue' | transloco: { n: int(t.overdue) } }}</em>
          </div>
        }
        @if (s.tenure; as t) {
          <div class="tile" data-test="tile-tenure">
            <small [attr.title]="'manager.tiles.tenure.hint' | transloco">{{ 'manager.tiles.tenure.label' | transloco }}</small>
            <b data-test="tenure-value">{{ years(t.companyYears) }}</b>
            <em>{{ 'manager.tiles.tenure.position' | transloco: { n: years(t.positionYears) } }}</em>
          </div>
        }
        @if (s.presence; as t) {
          <div class="tile" data-test="tile-presence">
            <small [attr.title]="'manager.tiles.presence.hint' | transloco">{{ 'manager.tiles.presence.label' | transloco }}</small>
            <b data-test="presence-value">{{ 'manager.tiles.presence.workingOf' | transloco: { n: int(t.working), m: int(t.headcount) } }}</b>
            <em>{{ 'manager.tiles.presence.working' | transloco }}</em>
            <em [class.warn]="num(t.absent) > 0" data-test="presence-absent">{{ 'manager.tiles.presence.absent' | transloco: { n: int(t.absent) } }}</em>
            <div class="kinds" data-test="presence-kinds">
              @for (k of presenceKinds(t); track k.kind) {
                @if (k.n > 0) { <span class="chip" [attr.data-kind]="k.kind">{{ 'manager.absenceKindShort.' + k.kind | transloco }}: {{ k.n }}</span> }
              }
            </div>
            <app-absence-freshness [freshness]="t.freshness" />
          </div>
          @if (t.balanceWarn; as b) {
            <div class="tile" data-test="tile-balance">
              <small [attr.title]="'manager.tiles.balance.hint' | transloco: { days: int(b.warnDays) }">{{ 'manager.tiles.balance.label' | transloco }}</small>
              <b data-test="balance-value">{{ has(b.people) ? int(b.people) : '—' }}</b>
              <em>{{ 'manager.tiles.balance.people' | transloco: { days: int(b.warnDays), n: has(b.people) ? int(b.people) : '—' } }}</em>
              @if (b.asOf) { <em data-test="balance-asof">{{ 'manager.tiles.balance.asOf' | transloco: { date: (b.asOf | kyivDate) } }}</em> }
            </div>
          }
        } @else if (presenceEmpty()) {
          <div class="tile" data-test="tile-presence-empty">
            <small>{{ 'manager.tiles.presence.label' | transloco }}</small>
            <em>{{ 'manager.tiles.presence.empty' | transloco }}</em>
          </div>
        }
        @if (s.learning; as t) {
          <div class="tile" data-test="tile-learning">
            <small [attr.title]="'manager.tiles.learning.hint' | transloco">{{ 'manager.tiles.learning.label' | transloco }}</small>
            <b data-test="learning-value">{{ int(t.mandatoryCompletionPercent) }}%</b>
            <em>{{ 'manager.tiles.learning.mandatory' | transloco }}</em>
            <em>{{ 'manager.tiles.learning.progress' | transloco: { progress: int(t.inProgress), assigned: int(t.assigned), completed: int(t.completed) } }}</em>
            <em [class.bad]="num(t.overdue) > 0" data-test="learning-overdue">{{ 'manager.tiles.learning.overdue' | transloco: { n: int(t.overdue) } }}</em>
            <a routerLink="/development/team" data-test="learning-link">{{ 'manager.tiles.learning.open' | transloco }}</a>
          </div>
        }
        @if (s.turnover; as t) {
          <div class="tile" data-test="tile-turnover">
            <small [attr.title]="'manager.tiles.turnover.hint' | transloco">{{ 'manager.tiles.turnover.label' | transloco: { m: int(t.months) } }}</small>
            <b data-test="turnover-value">{{ pct(t.turnoverPercent) }}</b>
            <em>{{ 'manager.tiles.turnover.left' | transloco: { left: int(t.left), avg: rate(t.averageHeadcount) } }}</em>
            <em [attr.title]="'manager.tiles.turnover.earlyHint' | transloco">{{ 'manager.tiles.turnover.early' | transloco: { p: pct(t.earlyTurnoverPercent), n: int(t.earlyLeft), c: int(t.earlyCohort), d: int(t.earlyLeaveDays) } }}</em>
          </div>
        }
      </div>
    } @else if (summaryFailed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="summary-failed" />
    }

    <div class="stack">
      <section class="card" data-test="home-inbox">
        <h2>
          {{ 'manager.home.inboxTitle' | transloco }}
          @if (inbox(); as i) { <span class="chip">{{ int(i.total) }}</span> }
          <span class="sp"></span>
          <a routerLink="/manager/inbox" data-test="inbox-all">{{ 'manager.home.all' | transloco }}</a>
        </h2>
        @if (inbox(); as i) {
          @if (i.items.length === 0) { <p class="mute" data-test="inbox-empty">{{ 'manager.inbox.empty' | transloco }}</p> }
          @else { <app-inbox-items [items]="i.items.slice(0, homeInbox)" /> }
        }
      </section>

      @if (deadlines(); as dl) {
        <section class="card" data-test="home-deadlines">
          <h2>{{ 'manager.deadlines.title' | transloco }}<span class="sp"></span><a routerLink="/manager/deadlines" data-test="deadlines-all">{{ 'manager.home.all' | transloco }}</a></h2>
          @if (dl.items.length === 0) { <p class="mute" data-test="deadlines-empty">{{ 'manager.deadlines.empty' | transloco }}</p> }
          @else { <app-deadline-table [rows]="dl.items.slice(0, homeRows)" [compact]="true" /> }
        </section>
      }

      @if (scope.sections().vacancies && vacancies(); as v) {
        <section class="card" data-test="home-vacancies">
          <h2>{{ 'manager.vacancies.title' | transloco }}<span class="sp"></span><a routerLink="/manager/vacancies">{{ 'manager.home.all' | transloco }}</a></h2>
          @if (v.items.length === 0) { <p class="mute">{{ 'manager.vacancies.empty' | transloco }}</p> }
          @else { <app-vacancy-table [rows]="v.items.slice(0, homeRows)" [thresholds]="v.ageThresholds" [compact]="true" /> }
        </section>
      }

      @if (scope.sections().newcomers && newcomers(); as n) {
        <section class="card" data-test="home-newcomers">
          <h2>{{ 'manager.newcomers.title' | transloco }}<span class="sp"></span><a routerLink="/manager/newcomers">{{ 'manager.home.all' | transloco }}</a></h2>
          @if (n.items.length === 0) { <p class="mute">{{ 'manager.newcomers.empty' | transloco }}</p> }
          @else { <app-newcomer-table [rows]="n.items.slice(0, homeRows)" /> }
        </section>
      }

      @if (staffing(); as st) {
        <section class="card" data-test="staffing-card">
          <h2>{{ 'manager.staffing.title' | transloco }}<span class="sp"></span>
            <span class="mute small">{{ 'manager.staffing.threshold' | transloco: { n: int(st.thresholdPercent) } }}</span></h2>
          @if (staffingRows().length === 0) { <p class="mute">{{ 'manager.staffing.empty' | transloco }}</p> }
          @else {
            <table class="t" data-test="staffing-table">
              <thead>
                <tr>
                  <th scope="col">{{ 'manager.staffing.columns.department' | transloco }}</th>
                  <th scope="col" class="num">{{ 'manager.staffing.columns.plan' | transloco }}</th>
                  <th scope="col" class="num">{{ 'manager.staffing.columns.fact' | transloco }}</th>
                  <th scope="col" class="num">{{ 'manager.staffing.columns.deviation' | transloco }}</th>
                  <th scope="col" class="num">{{ 'manager.staffing.columns.percent' | transloco }}</th>
                </tr>
              </thead>
              <tbody>
                @for (r of staffingRows(); track r.d.departmentId) {
                  <tr [class.low]="r.d.belowThreshold" data-test="staffing-row" [attr.data-low]="r.d.belowThreshold">
                    <td [style.padding-left.px]="8 + r.depth * 18">
                      @if (r.d.positions.length) {
                        <button type="button" class="linkbtn" [attr.aria-expanded]="isOpen(r.d.departmentId)" (click)="toggle(r.d.departmentId)" data-test="staffing-toggle">
                          {{ isOpen(r.d.departmentId) ? '▾' : '▸' }} {{ r.d.name }}
                        </button>
                      } @else { {{ r.d.name }} }
                    </td>
                    <td class="num">{{ rate(r.d.subtreePlannedRate) }}</td>
                    <td class="num">{{ rate(r.d.subtreeFilledFte) }}</td>
                    <td class="num" [class.bad]="num(r.d.subtreePlannedRate) - num(r.d.subtreeFilledFte) > 0">{{ signed(num(r.d.subtreeFilledFte) - num(r.d.subtreePlannedRate)) }}</td>
                    <td class="num">{{ pct(r.d.subtreeFillPercent) }}</td>
                  </tr>
                  @if (isOpen(r.d.departmentId)) {
                    @for (p of r.d.positions; track p.positionId) {
                      <tr data-test="position-row">
                        <td class="mute" [style.padding-left.px]="26 + r.depth * 18">{{ p.positionName }}</td>
                        <td class="num mute">{{ rate(p.plannedRate) }}</td>
                        <td class="num mute">{{ rate(p.filledFte) }}</td>
                        <td class="num mute">{{ signed(p.deviation) }}</td>
                        <td class="num mute">{{ pct(p.fillPercent) }}</td>
                      </tr>
                    }
                  }
                }
              </tbody>
            </table>
          }
        </section>
      }
    </div>
  `,
  styles: `${MANAGER_STYLES}
    .kinds { display: flex; gap: 4px; flex-wrap: wrap; }
    :host ::ng-deep .tile .fresh { margin-top: 4px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerHome {
  private readonly api = inject(ManagerCabinetService);
  protected readonly scope = inject(ManagerScope);
  protected readonly homeInbox = HOME_INBOX;
  protected readonly homeRows = HOME_ROWS;
  protected readonly int = int;
  protected readonly num = num;
  protected readonly pct = pct;
  protected readonly rate = rate;
  protected readonly signed = signed;
  protected readonly years = years;
  protected readonly has = has;

  protected readonly summary = signal<SummaryDto | null>(null);
  protected readonly summaryFailed = signal(false);
  protected readonly inbox = signal<InboxDto | null>(null);
  protected readonly vacancies = signal<VacanciesDto | null>(null);
  protected readonly newcomers = signal<NewcomersDto | null>(null);
  protected readonly staffing = signal<StaffingDto | null>(null);
  protected readonly deadlines = signal<DeadlinesDto | null>(null);
  /** Секція відсутностей доступна, але імпортів ще не було: порожній стан замість нулів. */
  protected readonly presenceEmpty = computed(() => this.scope.sections().absences && this.scope.absenceFreshness()?.hasAnyImport === false);
  private readonly open = signal<ReadonlySet<string>>(new Set());

  /** Підрозділи в порядку дерева (глибина за `parentId`), підпорядковані — за назвою. */
  protected readonly staffingRows = computed<StaffingRow[]>(() => {
    const all = this.staffing()?.departments ?? [];
    const ids = new Set(all.map((d) => d.departmentId));
    const byParent = new Map<string | null, DepartmentStaffingDto[]>();
    for (const d of all) {
      const key = d.parentId && ids.has(d.parentId) ? d.parentId : null;
      byParent.set(key, [...(byParent.get(key) ?? []), d]);
    }
    const out: StaffingRow[] = [];
    const walk = (parent: string | null, depth: number) => {
      for (const d of [...(byParent.get(parent) ?? [])].sort((a, b) => a.name.localeCompare(b.name, 'uk'))) {
        out.push({ d, depth });
        walk(d.departmentId, depth + 1);
      }
    };
    walk(null, 0);
    return out;
  });

  constructor() {
    effect(() => {
      const dep = this.scope.departmentId();
      untracked(() => this.load(dep));
    });
  }

  protected presenceKinds(t: PresenceTileDto): { kind: string; n: number }[] {
    return [
      { kind: 'annual_leave', n: num(t.byKind.annual) }, { kind: 'unpaid_leave', n: num(t.byKind.unpaid) }, { kind: 'sick_leave', n: num(t.byKind.sick) },
      { kind: 'maternity_leave', n: num(t.byKind.maternity) }, { kind: 'other', n: num(t.byKind.other) },
    ];
  }

  protected isOpen(id: string): boolean { return this.open().has(id); }

  protected toggle(id: string): void {
    this.open.update((s) => { const n = new Set(s); if (!n.delete(id)) n.add(id); return n; });
  }

  private load(dep: string | null): void {
    const departmentId = dep ?? undefined;
    this.summaryFailed.set(false);
    this.api.getManagerSummary({ departmentId }).subscribe({
      next: (s) => this.summary.set(s),
      error: () => { this.summary.set(null); this.summaryFailed.set(true); },
    });
    this.api.getManagerStaffing({ departmentId }, quiet()).subscribe({ next: (s) => this.staffing.set(s), error: () => this.staffing.set(null) });
    this.api.getManagerInbox({}, quiet()).subscribe({ next: (i) => this.inbox.set(i), error: () => this.inbox.set(null) });
    const sec = this.scope.sections();
    if (sec.team) this.api.getManagerDeadlines({ departmentId }, quiet()).subscribe({ next: (d) => this.deadlines.set(d), error: () => this.deadlines.set(null) });
    else this.deadlines.set(null);
    if (sec.vacancies) this.api.getManagerVacancies({ departmentId }, quiet()).subscribe({ next: (v) => this.vacancies.set(v), error: () => this.vacancies.set(null) });
    if (sec.newcomers) this.api.getManagerNewcomers({ departmentId }, quiet()).subscribe({ next: (n) => this.newcomers.set(n), error: () => this.newcomers.set(null) });
  }
}
