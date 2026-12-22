import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { DepartmentRisksDto, ManagerCabinetService, RiskDto, RiskSignalDto, RisksDto } from 'api';
import { UiButton, UiEmptyState, UiStatusBadge, UiSwitch } from 'ui';
import { listState } from '../../core/list-state';
import { MANAGER_STYLES, ManagerScope, int, num, quiet, rate } from './manager-common';

type Tone = 'bad' | 'ok' | 'neutral';

/** Спрацював ризик (чи окрема ознака). */
const fired = (x: { state: string }): boolean => x.state === 'fired';

/**
 * «Ризики» (`/manager/risks`, БВ-7): підрозділи з ризиком плинності, недоукомплектування й вигорання. Кожен висновок — словами й числами; що не враховано,
 * сказано прямо. Людей поіменно немає, малі групи — «приховано».
 */
@Component({
  selector: 'app-manager-risks',
  imports: [TranslocoPipe, UiButton, UiEmptyState, UiStatusBadge, UiSwitch],
  template: `
    @if (off()) {
      <ui-empty-state icon="info" [title]="'manager.risks.off' | transloco" data-test="risks-off" />
    } @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="risks-failed">
        <button uiButton type="button" (click)="reload()">{{ 'manager.failed.retry' | transloco }}</button>
      </ui-empty-state>
    } @else if (data(); as d) {
      <div class="stack">
        <p class="lead">{{ 'manager.risks.intro' | transloco: { min: int(d.thresholds.minGroup) } }}</p>
        <div class="row">
          <span class="grow" data-test="risks-count">{{ 'manager.risks.count' | transloco: { n: withRisk().length, total: int(d.departmentsTotal) } }}</span>
          <span class="check"><ui-switch [checked]="state.flag('only')" (checkedChange)="state.set({ only: $event })" [label]="'manager.risks.only' | transloco" data-test="risks-only" />{{ 'manager.risks.only' | transloco }}</span>
        </div>
        @if (d.truncated) { <p class="notice" data-test="risks-truncated">{{ 'manager.risks.truncated' | transloco: { n: d.departments.length, total: int(d.departmentsTotal) } }}</p> }

        @for (row of rows(); track row.departmentId) {
          <details class="card" [open]="hasRisk(row)" data-test="risk-row">
            <summary>
              <span class="grow"><b>{{ row.name }}</b>@if (row.parentName) { <span class="mute small"> · {{ row.parentName }}</span> }</span>
              @for (r of row.risks; track r.kind) {
                <ui-status-badge [tone]="tone(r)" [attr.data-risk]="r.kind" [attr.data-state]="r.state">{{ 'manager.risks.kind.' + r.kind | transloco }}: {{ 'manager.risks.state.' + r.state | transloco }}</ui-status-badge>
              }
            </summary>
            <p class="mute small">
              {{ 'manager.risks.staff' | transloco: { filled: rate(row.filledFte), planned: rate(row.plannedRate) } }}
              @if (row.openVacancies !== null) { {{ 'manager.risks.vacancies' | transloco: { n: int(row.openVacancies), old: int(row.oldVacancies), days: int(d.oldVacancyDays) } }} }
            </p>
            @for (r of row.risks; track r.kind) {
              <section [attr.data-test]="'risk-' + r.kind">
                <h3>{{ 'manager.risks.kind.' + r.kind | transloco }}</h3>
                <p>{{ 'manager.risks.why.' + r.kind + '.' + r.state | transloco: { need: int(d.thresholds.burnoutMinSignals) } }}</p>
                <ul>
                  @for (s of r.signals; track s.code) {
                    <li [class.hit]="hit(s)" [attr.data-signal]="s.code">{{ key(s) | transloco: params(s, d) }}</li>
                  }
                </ul>
              </section>
            }
          </details>
        } @empty {
          <ui-empty-state [icon]="d.departments.length ? 'check' : 'info'" [title]="(d.departments.length ? 'manager.risks.noneAtRisk' : 'manager.risks.empty') | transloco"
                          [description]="d.departments.length ? ('manager.risks.noneAtRiskText' | transloco) : ''" data-test="risks-empty" />
        }

        <section class="card" data-test="risk-notes">
          <h2>{{ 'manager.risks.notesTitle' | transloco }}</h2>
          <ul>@for (n of d.notes; track n.code) { <li [attr.data-note]="n.code">{{ 'manager.risks.note.' + n.code | transloco: { n: int(n.value), month: month(n.value) } }}</li> }</ul>
        </section>
      </div>
    } @else { <p class="mute" data-test="risks-loading">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: `${MANAGER_STYLES}
    .lead { margin: 0; font-size: 13px; color: var(--ui-ink-2); max-width: 900px; }
    details.card { display: block; }
    summary { display: flex; gap: 8px; align-items: center; cursor: pointer; flex-wrap: wrap; }
    summary:focus-visible { outline: 2px solid var(--ui-focus); outline-offset: 2px; }
    details p { margin: 8px 0 0; }
    h3 { font-size: 13px; font-weight: 600; margin: 12px 0 0; }
    ul { margin: 6px 0 0; padding-left: 18px; display: flex; flex-direction: column; gap: 4px; }
    li.hit { font-weight: 600; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerRisks {
  private readonly api = inject(ManagerCabinetService);
  private readonly scope = inject(ManagerScope);
  protected readonly state = listState('manager-risks', { only: '' });
  protected readonly data = signal<RisksDto | null>(null);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly int = int;
  protected readonly rate = rate;
  protected readonly withRisk = computed(() => (this.data()?.departments ?? []).filter((d) => this.hasRisk(d)));
  protected readonly rows = computed(() => (this.state.flag('only') ? this.withRisk() : (this.data()?.departments ?? [])));
  /** Відповідь для попереднього підрозділу не перезаписує новішу. */
  private seq = 0;

  constructor() {
    effect(() => {
      const dep = this.scope.departmentId();
      untracked(() => this.load(dep));
    });
  }

  protected reload(): void { this.load(this.scope.departmentId()); }
  protected hasRisk(d: DepartmentRisksDto): boolean { return d.risks.some(fired); }
  protected hit(s: RiskSignalDto): boolean { return fired(s); }
  protected tone(r: RiskDto): Tone { return fired(r) ? 'bad' : r.state === 'ok' ? 'ok' : 'neutral'; }

  /** Місяць примітки (РРРРММ) як ММ.РРРР. */
  protected month(v: number | string | null): string { const n = num(v); return `${String(n % 100).padStart(2, '0')}.${Math.floor(n / 100)}`; }

  /** Речення ознаки: з числами, «приховано» або «немає даних». */
  protected key(s: RiskSignalDto): string {
    return `manager.risks.signal.${s.code}.${s.state === 'hidden' || s.state === 'no_data' ? s.state : 'text'}`;
  }

  protected params(s: RiskSignalDto, d: RisksDto): Record<string, string> {
    const t = d.thresholds;
    return {
      value: rate(num(s.value)), threshold: int(s.threshold), count: rate(s.count), of: rate(s.of), months: int(t.turnoverRecentMonths), exits: int(t.turnoverMinExits),
      staffing: int(t.staffingMinPercent), days: int(t.balanceDays), leaves: int(t.sickLeaves), hours: int(t.overtimeHours), min: int(t.minGroup),
    };
  }

  private load(departmentId: string | null): void {
    const id = ++this.seq;
    this.data.set(null);
    this.failed.set(false);
    this.api.getManagerRisks(departmentId ? { departmentId } : {}, quiet()).subscribe({
      next: (d) => { if (id === this.seq) { this.data.set(d); this.off.set(false); } },
      error: (e: unknown) => {
        if (id !== this.seq) return;
        const off = e instanceof HttpErrorResponse && e.status === 404 && e.error?.code !== 'department_not_found';
        this.off.set(off);
        this.failed.set(!off);
      },
    });
  }
}
