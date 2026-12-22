import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { NgTemplateOutlet } from '@angular/common';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningDashboardDto, LearningDashboardRowDto } from 'api';
import { UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { kyivDay } from './kyiv-time';

interface Filter { year: number; period: string; enterpriseId: string; function: string; category: string; courseId: string }
interface Cut { key: string; rows: LearningDashboardRowDto[]; need: boolean }

/**
 * Дашборд обов'язкового навчання (ТЗ 8, БВ-20; `development.events.report`): потреба, план, факт та інструктажі за місяць, квартал або рік з розрізами.
 * Лише кількості. Людина у двох заходах — одна людина й дві участі, тому обидва числа стоять поруч.
 */
@Component({
  selector: 'app-training-dashboard',
  imports: [TranslocoPipe, RouterLink, NgTemplateOutlet, KyivDatePipe, UiFormField, UiPageHeader, UiEmptyState],
  template: `
    <ui-page-header [title]="'development.dashboard.title' | transloco" [subtitle]="'development.dashboard.subtitle' | transloco">
      <a routerLink="/development/needs">{{ 'development.need.open' | transloco }}</a>
      <a routerLink="/development/reports" data-test="db-reports">{{ 'development.reports.title' | transloco }}</a>
    </ui-page-header>
    @if (off()) {
      <ui-empty-state icon="graduation" [title]="'development.dashboard.title' | transloco" [description]="'development.events.off' | transloco" data-test="db-off" />
    } @else {
      <div class="bar">
        <ui-form-field #fld1 [label]="'development.need.year' | transloco">
          <select [id]="fld1.controlId" (change)="set({ year: +$any($event.target).value })" data-test="db-year">@for (y of years; track y) { <option [value]="y" [selected]="y === filter().year">{{ y }}</option> }</select>
        </ui-form-field>
        <ui-form-field #fld2 [label]="'development.dashboard.period' | transloco">
          <select [id]="fld2.controlId" (change)="set({ period: $any($event.target).value })" data-test="db-period">
            <option value="" [selected]="!filter().period">{{ 'development.dashboard.wholeYear' | transloco }}</option>
            @for (q of quarters; track q) { <option [value]="'q' + q" [selected]="filter().period === 'q' + q">{{ 'development.dashboard.quarter' | transloco: { n: q } }}</option> }
            @for (m of months; track m) { <option [value]="'m' + m" [selected]="filter().period === 'm' + m">{{ 'development.dashboard.month.' + m | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (data(); as d) {
          <ui-form-field #fld3 [label]="'development.need.col.enterprise' | transloco">
            <select [id]="fld3.controlId" (change)="set({ enterpriseId: $any($event.target).value })" data-test="db-enterprise">
              <option value="">{{ 'development.dashboard.all' | transloco }}</option>
              @for (e of d.options.enterprises; track e.id) { <option [value]="e.id" [selected]="e.id === filter().enterpriseId">{{ e.name }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #fld4 [label]="'development.dashboard.function' | transloco">
            <select [id]="fld4.controlId" (change)="set({ function: $any($event.target).value })" data-test="db-function">
              <option value="">{{ 'development.dashboard.all' | transloco }}</option>
              @for (v of d.options.functions; track v) { <option [value]="v" [selected]="v === filter().function">{{ v }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #fld5 [label]="'development.dashboard.category' | transloco">
            <select [id]="fld5.controlId" (change)="set({ category: $any($event.target).value })" data-test="db-category">
              <option value="">{{ 'development.dashboard.all' | transloco }}</option>
              @for (v of d.options.categories; track v) { <option [value]="v" [selected]="v === filter().category">{{ v }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #fld6 [label]="'development.need.col.course' | transloco">
            <select [id]="fld6.controlId" (change)="set({ courseId: $any($event.target).value })" data-test="db-course">
              <option value="">{{ 'development.dashboard.all' | transloco }}</option>
              @for (c of d.options.courses; track c.id) { <option [value]="c.id" [selected]="c.id === filter().courseId">{{ c.name }}</option> }
            </select>
          </ui-form-field>
        }
      </div>

      @if (failed()) {
        <ui-empty-state icon="graduation" [title]="'development.fact.failedTitle' | transloco" [description]="'development.fact.failedText' | transloco" data-test="db-failed" />
      } @else if (data(); as d) {
        <p class="muted" data-test="db-range">{{ d.from | kyivDate }} – {{ d.to | kyivDate }}@if (d.partial) { · {{ 'development.dashboard.partial' | transloco }} }</p>
        <dl class="tiles" [attr.aria-busy]="loading()">
          <div data-test="db-need">
            <dt>{{ 'development.dashboard.need' | transloco }}</dt>
            @if (d.need; as n) {
              <dd>{{ n.percent === null ? '—' : n.percent + ' %' }}</dd>
              <p>{{ 'development.dashboard.needText' | transloco: { done: n.done, need: n.need, people: n.people } }}</p>
            } @else { <dd>—</dd><p>{{ 'development.dashboard.needMissing' | transloco }}</p> }
          </div>
          <div data-test="db-planned"><dt>{{ 'development.dashboard.planned' | transloco }}</dt><dd>{{ d.total.plannedPeople }}</dd>
            <p>{{ 'development.dashboard.participations' | transloco: { n: d.total.plannedParticipations } }}</p></div>
          <div data-test="db-attended"><dt>{{ 'development.dashboard.attended' | transloco }}</dt><dd>{{ d.total.attendedPeople }}</dd>
            <p>{{ 'development.dashboard.participationsHours' | transloco: { n: d.total.attendedParticipations, h: d.total.hours } }}</p></div>
          <div data-test="db-briefed"><dt>{{ 'development.dashboard.briefed' | transloco }}</dt><dd>{{ d.total.briefedPeople }}</dd>
            <p>{{ 'development.dashboard.briefedText' | transloco: { n: d.events.briefings, outside: d.total.outsideCount } }}</p></div>
          <div data-test="db-events"><dt>{{ 'development.dashboard.eventsDone' | transloco }}</dt><dd>{{ d.events.done }}</dd>
            <p>{{ 'development.dashboard.eventsText' | transloco: { planned: d.events.planned, running: d.events.inProgress, cancelled: d.events.cancelled, moved: d.events.rescheduled } }}</p></div>
        </dl>
        @if (empty()) {
          <ui-empty-state icon="graduation" [title]="'development.dashboard.emptyTitle' | transloco" [description]="'development.dashboard.emptyText' | transloco" data-test="db-empty" />
        } @else {
          @for (c of cuts(); track c.key) {
            @if (c.rows.length) { <ng-container [ngTemplateOutlet]="cut" [ngTemplateOutletContext]="{ $implicit: c }" /> }
          }
        }
      }
    }

    <ng-template #cut let-c>
      <section>
        <h2>{{ 'development.dashboard.cut.' + c.key | transloco }}</h2>
        <table class="grid" [attr.data-test]="'db-cut-' + c.key">
          <thead><tr>
            <th scope="col">{{ 'development.dashboard.value' | transloco }}</th>
            @if (c.need) { <th scope="col" class="n">{{ 'development.dashboard.col.need' | transloco }}</th> }
            <th scope="col" class="n">{{ 'development.dashboard.col.planned' | transloco }}</th><th scope="col" class="n">{{ 'development.dashboard.col.attended' | transloco }}</th>
            <th scope="col" class="n">{{ 'development.dashboard.col.hours' | transloco }}</th><th scope="col" class="n">{{ 'development.dashboard.col.briefed' | transloco }}</th>
          </tr></thead>
          <tbody>
            @for (r of rows(c); track $index) {
              <tr>
                <td>{{ r.name ?? ('development.need.clusterUnknown' | transloco) }}</td>
                @if (c.need) { <td class="n">@if (r.need) { {{ r.needDone }} / {{ r.need }} · {{ r.percent }} % } @else { — }</td> }
                <td class="n">{{ r.stat.plannedPeople }} / {{ r.stat.plannedParticipations }}</td><td class="n">{{ r.stat.attendedPeople }} / {{ r.stat.attendedParticipations }}</td>
                <td class="n">{{ r.stat.hours }}</td>
                <td class="n">{{ r.stat.briefedPeople }} / {{ r.stat.briefedParticipations }}@if (+r.stat.outsideCount > 0) { <span class="muted"> · {{ 'development.briefings.outside' | transloco: { n: r.stat.outsideCount } }}</span> }</td>
              </tr>
            }
          </tbody>
        </table>
      </section>
    </ng-template>
  `,
  styles: `
    .bar { display: flex; gap: 12px; align-items: end; margin-bottom: 12px; flex-wrap: wrap; }
    .bar ui-form-field { min-width: 130px; max-width: 240px; }
    .muted { color: var(--ui-mute); }
    .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 12px; margin: 12px 0 20px; }
    .tiles > div { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 12px 14px; }
    .tiles dt { color: var(--ui-mute); font-size: 13px; }
    .tiles dd { margin: 4px 0; font-size: 24px; font-weight: 600; font-variant-numeric: tabular-nums; }
    .tiles p { margin: 0; font-size: 12px; color: var(--ui-mute); }
    section { margin-bottom: 24px; }
    h2 { font-size: 15px; margin: 0 0 8px; }
    .grid { width: 100%; border-collapse: collapse; font-size: 13px; }
    .grid th, .grid td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); text-align: left; }
    .grid .n { text-align: right; font-variant-numeric: tabular-nums; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TrainingDashboard {
  private readonly api = inject(DevelopmentService);
  private readonly thisYear = Number(kyivDay(new Date().toISOString()).slice(0, 4));

  protected readonly years = Array.from({ length: 4 }, (_, i) => this.thisYear + 1 - i);
  protected readonly quarters = [1, 2, 3, 4];
  protected readonly months = Array.from({ length: 12 }, (_, i) => i + 1);
  protected readonly filter = signal<Filter>({ year: this.thisYear, period: '', enterpriseId: '', function: '', category: '', courseId: '' });
  protected readonly data = signal<LearningDashboardDto | null>(null);
  protected readonly loading = signal(false);
  protected readonly failed = signal(false);
  protected readonly off = signal(false);
  protected readonly cuts = computed<Cut[]>(() => {
    const d = this.data();
    return d ? [
      { key: 'enterprise', rows: d.byEnterprise, need: true }, { key: 'cluster', rows: d.byCluster, need: true }, { key: 'course', rows: d.byCourse, need: true },
      { key: 'function', rows: d.byFunction, need: false }, { key: 'category', rows: d.byCategory, need: false },
    ] : [];
  });
  protected readonly empty = computed(() => this.cuts().every((c) => c.rows.length === 0));
  /** Відповідь на попередній фільтр не перезаписує новішу. */
  private request = 0;

  constructor() { this.load(); }

  protected rows(c: unknown): LearningDashboardRowDto[] { return (c as Cut).rows; }

  protected set(patch: Partial<Filter>): void {
    this.filter.update((f) => ({ ...f, ...patch }));
    this.load();
  }

  private load(): void {
    const f = this.filter();
    const id = ++this.request;
    const n = Number(f.period.slice(1));
    this.loading.set(true);
    this.api.getTrainingDashboard({
      year: f.year, ...(f.period.startsWith('q') ? { quarter: n } : f.period ? { month: n } : {}), ...(f.enterpriseId ? { enterpriseId: f.enterpriseId } : {}),
      ...(f.function ? { function: f.function } : {}), ...(f.category ? { category: f.category } : {}), ...(f.courseId ? { courseId: f.courseId } : {}),
    }).subscribe({
      next: (d) => { if (id === this.request) { this.data.set(d); this.failed.set(false); this.loading.set(false); } },
      error: (e: unknown) => {
        if (id !== this.request) return;
        this.loading.set(false);
        if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); else this.failed.set(true);
      },
    });
  }
}
