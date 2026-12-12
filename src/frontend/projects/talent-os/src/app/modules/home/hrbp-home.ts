import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { ExitAnalyticsDto, ManagerCabinetService, NewcomerRowDto, OffboardingService, VacancyRowDto } from 'api';
import { UiButton } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ManagerScope, kyivToday, num, quiet } from '../manager/manager-common';

type State<T> = { kind: 'loading' } | { kind: 'ok'; data: T } | { kind: 'error' } | { kind: 'forbidden' };
const ROWS = 5;
const failure = (e: unknown): State<never> =>
  (e instanceof HttpErrorResponse && (e.status === 403 || e.status === 404) ? { kind: 'forbidden' } : { kind: 'error' });

/**
 * Головна HRBP (F-102): три незалежні віджети призначених підрозділів — вакансії, адаптація, плинність.
 * Кожне джерело має власний стан і повтор; підсумки не зводяться в один «рейтинг ризиків» (зведення — після API).
 * Без області — пояснення без жодного запиту; підрозділ завжди конкретний (обраний або перший з області), тож запиту
 * «вся компанія» немає. Відмова чи інший підрозділ очищає попередні числа.
 */
@Component({
  selector: 'app-hrbp-home',
  imports: [RouterLink, TranslocoPipe, UiButton, KyivDatePipe],
  template: `
    <section class="hb" data-test="home-hrbp" [attr.aria-label]="'hrbp.title' | transloco">
      <header class="hd">
        <h2>{{ 'hrbp.title' | transloco }}</h2>
        @if (roots().length > 1) {
          <select [value]="department() ?? ''" (change)="scope.select($any($event.target).value)" [attr.aria-label]="'hrbp.department' | transloco" data-test="hrbp-department">
            @for (r of roots(); track r.id) { <option [value]="r.id" [selected]="r.id === department()">{{ r.name }}</option> }
          </select>
        }
        <span class="ui-mute small">{{ 'hrbp.separate' | transloco }}</span>
      </header>

      @if (!scope.loaded()) {
        <div class="skel" aria-hidden="true"><span></span><span></span><span></span></div>
      } @else if (scope.off()) {
        <p class="ui-mute" data-test="hrbp-off">{{ 'hrbp.off' | transloco }}</p>
      } @else if (scope.failed()) {
        <div class="state" role="alert" data-test="hrbp-scope-error">
          <p>{{ 'hrbp.scopeError' | transloco }}</p>
          <button uiButton size="sm" type="button" (click)="retryScope()">{{ 'peek.retry' | transloco }}</button>
        </div>
      } @else if (!department()) {
        <p class="ui-mute" data-test="hrbp-no-scope">{{ 'hrbp.noScope' | transloco }}</p>
      } @else {
        <div class="grid">
          <section class="card" data-test="hrbp-vacancies">
            <h3>{{ 'hrbp.vacancies.title' | transloco }}</h3>
            @switch (vacancies().kind) {
              @case ('loading') { <div class="skel" aria-hidden="true"><span></span></div> }
              @case ('error') {
                <p class="ui-mute" role="alert">{{ 'hrbp.vacancies.error' | transloco }}</p>
                <button uiButton size="sm" type="button" (click)="loadVacancies()" data-test="hrbp-vacancies-retry">{{ 'peek.retry' | transloco }}</button>
              }
              @case ('forbidden') { <p class="ui-mute" data-test="hrbp-vacancies-forbidden">{{ 'hrbp.vacancies.forbidden' | transloco }}</p> }
              @default {
                @if (vacancyRows(); as v) {
                  <p class="sum" data-test="hrbp-vacancies-sum">{{ 'hrbp.vacancies.summary' | transloco: { open: v.total, overdue: v.overdue } }}</p>
                  <ul>
                    @for (r of v.rows; track r.vacancyId) {
                      <li><span class="t">{{ r.title }}<small class="ui-mute">{{ r.departmentName }}</small></span>
                        @if (num(r.slaOverdue) > 0) { <span class="bad ui-mono">{{ num(r.slaOverdue) }}</span> }</li>
                    } @empty { <li class="ui-mute">{{ 'hrbp.vacancies.empty' | transloco }}</li> }
                  </ul>
                }
              }
            }
            <a routerLink="/manager/vacancies" class="all">{{ 'hrbp.vacancies.all' | transloco }}</a>
          </section>

          <section class="card" data-test="hrbp-newcomers">
            <h3>{{ 'hrbp.newcomers.title' | transloco }}</h3>
            @switch (newcomers().kind) {
              @case ('loading') { <div class="skel" aria-hidden="true"><span></span></div> }
              @case ('error') {
                <p class="ui-mute" role="alert">{{ 'hrbp.newcomers.error' | transloco }}</p>
                <button uiButton size="sm" type="button" (click)="loadNewcomers()" data-test="hrbp-newcomers-retry">{{ 'peek.retry' | transloco }}</button>
              }
              @case ('forbidden') { <p class="ui-mute" data-test="hrbp-newcomers-forbidden">{{ 'hrbp.newcomers.forbidden' | transloco }}</p> }
              @default {
                @if (newcomerRows(); as n) {
                  <p class="sum" data-test="hrbp-newcomers-sum">{{ 'hrbp.newcomers.summary' | transloco: { count: n.total, overdue: n.overdue } }}</p>
                  <ul>
                    @for (r of n.rows; track r.caseId) {
                      <li><span class="t">{{ r.newcomerName }}<small class="ui-mute">{{ r.positionName }} · {{ r.departmentName }}</small></span>
                        <span class="bad ui-mono">{{ num(r.tasksOverdue) }}</span></li>
                    } @empty { <li class="ui-mute">{{ 'hrbp.newcomers.empty' | transloco }}</li> }
                  </ul>
                }
              }
            }
            <a routerLink="/manager/newcomers" class="all">{{ 'hrbp.newcomers.all' | transloco }}</a>
          </section>

          <section class="card" data-test="hrbp-turnover">
            <h3>{{ 'hrbp.turnover.title' | transloco }}</h3>
            <p class="ui-mute small">{{ 'hrbp.turnover.period' | transloco: { from: (from | kyivDate) } }}</p>
            @switch (turnover().kind) {
              @case ('loading') { <div class="skel" aria-hidden="true"><span></span></div> }
              @case ('error') {
                <p class="ui-mute" role="alert">{{ 'hrbp.turnover.error' | transloco }}</p>
                <button uiButton size="sm" type="button" (click)="loadTurnover()" data-test="hrbp-turnover-retry">{{ 'peek.retry' | transloco }}</button>
              }
              @case ('forbidden') { <p class="ui-mute" data-test="hrbp-turnover-forbidden">{{ 'hrbp.turnover.forbidden' | transloco }}</p> }
              @default {
                @if (analytics(); as a) {
                  @if (a.suppressed) {
                    <p class="ui-mute" data-test="hrbp-turnover-hidden">{{ 'hrbp.turnover.hidden' | transloco: { min: num(a.minGroup) } }}</p>
                  } @else if (a.total === null || a.total === undefined) {
                    <p data-test="hrbp-turnover-zero">{{ 'hrbp.turnover.zero' | transloco }}</p>
                  } @else {
                    <p data-test="hrbp-turnover-total"><span class="big ui-mono">{{ num(a.total) }}</span> <span class="ui-mute">{{ 'hrbp.turnover.total' | transloco }}</span></p>
                  }
                }
              }
            }
            <a routerLink="/offboarding/analytics" [queryParams]="{ departmentId: department(), period: 'quarter', from }" class="all" data-test="hrbp-turnover-open">{{ 'hrbp.turnover.open' | transloco }}</a>
          </section>
        </div>
      }
    </section>
  `,
  styles: `
    .hb { display: flex; flex-direction: column; gap: 12px; margin-bottom: 16px; }
    .hd { display: flex; align-items: center; gap: 12px; } h2 { font-size: 16px; font-weight: 600; margin: 0; }
    .hd select { font: inherit; font-size: 13px; }
    .small { font-size: 12px; }
    .grid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 12px; align-items: start; }
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 14px; font-size: 13px; display: flex; flex-direction: column; gap: 8px; min-width: 0; }
    h3 { font-size: 13px; font-weight: 600; margin: 0; } p { margin: 0; }
    .sum { color: var(--ui-ink-2); }
    ul { list-style: none; margin: 0; padding: 0; }
    li { display: flex; justify-content: space-between; gap: 8px; align-items: center; padding: 6px 0; border-bottom: 1px solid var(--ui-line); }
    .t { display: flex; flex-direction: column; min-width: 0; } .t, .t small { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .bad { color: var(--ui-bad); font-weight: 600; }
    .big { font-size: 20px; font-weight: 600; }
    .all { font-size: 12px; }
    .state { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 40px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HrbpHome implements OnInit {
  protected readonly scope = inject(ManagerScope);
  private readonly cabinet = inject(ManagerCabinetService);
  private readonly offboarding = inject(OffboardingService);

  protected readonly num = num;
  protected readonly from = kyivToday();
  protected readonly roots = computed(() => this.scope.scope()?.roots ?? []);
  /** Конкретний підрозділ області: обраний або перший; без області — null і жодного запиту. */
  protected readonly department = computed(() => {
    const roots = this.roots();
    if (!roots.length) return null;
    const id = this.scope.departmentId();
    return id && roots.some((r) => r.id === id) ? id : roots[0].id;
  });

  protected readonly vacancies = signal<State<VacancyRowDto[]>>({ kind: 'loading' });
  protected readonly newcomers = signal<State<NewcomerRowDto[]>>({ kind: 'loading' });
  protected readonly turnover = signal<State<ExitAnalyticsDto>>({ kind: 'loading' });
  private readonly seq = { vacancies: 0, newcomers: 0, turnover: 0 };

  protected readonly vacancyRows = computed(() => {
    const s = this.vacancies();
    if (s.kind !== 'ok') return null;
    const sorted = [...s.data].sort((a, b) => num(b.slaOverdue) - num(a.slaOverdue) || num(b.ageDays) - num(a.ageDays));
    return { total: s.data.length, overdue: s.data.filter((v) => num(v.slaOverdue) > 0).length, rows: sorted.slice(0, ROWS) };
  });
  protected readonly newcomerRows = computed(() => {
    const s = this.newcomers();
    if (s.kind !== 'ok') return null;
    const risky = s.data.filter((n) => num(n.tasksOverdue) > 0).sort((a, b) => num(b.tasksOverdue) - num(a.tasksOverdue));
    return { total: s.data.length, overdue: risky.length, rows: risky.slice(0, ROWS) };
  });
  protected readonly analytics = computed(() => { const s = this.turnover(); return s.kind === 'ok' ? s.data : null; });

  constructor() {
    effect(() => {
      const d = this.department();
      untracked(() => { if (d) { this.loadVacancies(); this.loadNewcomers(); this.loadTurnover(); } });
    });
  }

  ngOnInit(): void { void this.scope.load(); }

  protected retryScope(): void { this.scope.clear(); void this.scope.load(); }

  loadVacancies(): void {
    const mine = ++this.seq.vacancies;
    this.vacancies.set({ kind: 'loading' });
    this.cabinet.getManagerVacancies({ departmentId: this.department()! }, quiet()).subscribe({
      next: (v) => { if (mine === this.seq.vacancies) this.vacancies.set({ kind: 'ok', data: v.items }); },
      error: (e) => { if (mine === this.seq.vacancies) this.vacancies.set(failure(e)); },
    });
  }

  loadNewcomers(): void {
    const mine = ++this.seq.newcomers;
    this.newcomers.set({ kind: 'loading' });
    this.cabinet.getManagerNewcomers({ departmentId: this.department()! }, quiet()).subscribe({
      next: (v) => { if (mine === this.seq.newcomers) this.newcomers.set({ kind: 'ok', data: v.items }); },
      error: (e) => { if (mine === this.seq.newcomers) this.newcomers.set(failure(e)); },
    });
  }

  loadTurnover(): void {
    const mine = ++this.seq.turnover;
    this.turnover.set({ kind: 'loading' });
    this.offboarding.getExitAnalytics({ period: 'quarter', from: this.from, departmentId: this.department()! }, quiet()).subscribe({
      next: (a) => { if (mine === this.seq.turnover) this.turnover.set({ kind: 'ok', data: a }); },
      error: (e) => { if (mine === this.seq.turnover) this.turnover.set(failure(e)); },
    });
  }
}
