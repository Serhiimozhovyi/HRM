import { ChangeDetectionStrategy, Component, effect, inject, signal, untracked } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { EngagementDepartmentDto, EngagementService, KpiYearDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ManagerScope, int, rate } from '../manager/manager-common';
import { MANAGER_STYLES, isOff, kyivToday, lightTone, quiet } from './engagement-common';
import { KpiForm, KpiFormTarget } from './kpi-form';

/** Вкладка «КРІ»: річні показники посад підрозділу — ціль, факт, відсоток виконання й колір. Показники власної посади лише для перегляду. */
@Component({
  selector: 'app-kpi-page',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiEmptyState, UiFormField, UiStatusBadge, KpiForm],
  template: `
    <div class="filters">
      <ui-form-field #y [label]="'engagement.kpi.year' | transloco">
        <select [id]="y.controlId" (change)="year.set(+$any($event.target).value)" data-test="kpi-year">@for (x of years; track x) { <option [value]="x" [selected]="x === year()">{{ x }}</option> }</select>
      </ui-form-field>
      <span class="grow"></span>
      @if (departments().length) { <button uiButton variant="primary" type="button" (click)="form.set({ goal: null })" data-test="kpi-add">{{ 'engagement.kpi.add' | transloco }}</button> }
    </div>
    @if (off()) { <ui-empty-state icon="info" [title]="'engagement.off' | transloco" data-test="kpi-off" /> }
    @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'engagement.failed' | transloco"><button uiButton type="button" (click)="reload()">{{ 'engagement.retry' | transloco }}</button></ui-empty-state>
    } @else if (data(); as d) {
      <div class="stack">
        @for (p of d.positions; track p.departmentId + p.positionId) {
          <section class="card" data-test="kpi-position">
            <h2>{{ p.positionName }} <span class="mute small">{{ p.departmentName }}</span><span class="sp"></span>
              <ui-status-badge [tone]="tone(p.light)">{{ p.percent === null ? ('engagement.kpi.noFact' | transloco) : ('engagement.kpi.done' | transloco: { n: int(p.percent) }) }}</ui-status-badge>
              @if (p.editable) { <button uiButton size="sm" type="button" (click)="form.set({ goal: null, position: p })" [attr.aria-label]="('engagement.kpi.add' | transloco) + ': ' + p.positionName">{{ 'engagement.kpi.addShort' | transloco }}</button> }
            </h2>
            @if (!p.editable) { <p class="notice" data-test="kpi-own">{{ 'engagement.kpi.own' | transloco }}</p> }
            <table class="t">
              <thead><tr><th scope="col">{{ 'engagement.kpi.goal' | transloco }}</th><th scope="col" class="num">{{ 'engagement.kpi.weight' | transloco }}</th><th scope="col" class="num">{{ 'engagement.kpi.target' | transloco }}</th><th scope="col" class="num">{{ 'engagement.kpi.actual' | transloco }}</th><th scope="col">{{ 'engagement.kpi.asOf' | transloco }}</th><th scope="col">{{ 'engagement.kpi.result' | transloco }}</th></tr></thead>
              <tbody>
                @for (g of p.goals; track g.id) {
                  <tr>
                    <td>@if (p.editable) { <button class="linkbtn title" type="button" (click)="form.set({ goal: g, position: p })" data-test="kpi-open">{{ g.title }}</button> } @else { {{ g.title }} }
                      <span class="mute small">{{ 'engagement.kpi.dir.' + g.direction | transloco }}</span></td>
                    <td class="num">{{ g.weight }}%</td><td class="num">{{ rate(g.target) }} {{ g.unit }}</td><td class="num">{{ g.actual === null ? '—' : rate(g.actual) + ' ' + g.unit }}</td>
                    <td>{{ g.actualOn | kyivDate }}</td>
                    <td><ui-status-badge [tone]="tone(g.light)">{{ g.percent === null ? ('engagement.kpi.noFact' | transloco) : int(g.percent) + '%' }}</ui-status-badge></td>
                  </tr>
                }
              </tbody>
            </table>
            @if (+p.weight < 100) { <p class="mute small foot" data-test="kpi-weight-left">{{ 'engagement.kpi.weightLeft' | transloco: { n: p.weight } }}</p> }
          </section>
        } @empty { <ui-empty-state icon="info" [title]="'engagement.kpi.empty' | transloco: { year: d.year }" [description]="'engagement.kpi.emptyText' | transloco" data-test="kpi-empty" /> }
        @if (d.positions.length) { <p class="mute small foot">{{ 'engagement.kpi.legend' | transloco: { n: d.yellowFrom } }}</p> }
      </div>
    } @else { <p class="mute" role="status">{{ 'app.loading' | transloco }}</p> }
    @if (form(); as f) { <app-kpi-form [target]="f" [year]="year()" [departments]="departments()" [preset]="scope.departmentId()" (closed)="form.set(null)" (saved)="form.set(null); reload()" /> }
  `,
  styles: `${MANAGER_STYLES} .foot { margin: 0; } .title { font-size: 13px; text-align: left; } td .small { display: block; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class KpiPage {
  private readonly api = inject(EngagementService);
  protected readonly scope = inject(ManagerScope);
  private readonly now = Number(kyivToday().slice(0, 4));
  protected readonly years = [this.now + 1, this.now, this.now - 1, this.now - 2];
  protected readonly year = signal(this.now);
  protected readonly data = signal<KpiYearDto | null>(null);
  protected readonly departments = signal<EngagementDepartmentDto[]>([]);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly form = signal<KpiFormTarget | null>(null);
  protected readonly int = int;
  protected readonly rate = rate;
  protected readonly tone = lightTone;
  private seq = 0;

  constructor() {
    this.api.listKpiDepartments({}, quiet()).subscribe({ next: (d) => this.departments.set(d), error: () => undefined });
    effect(() => {
      this.year();
      this.scope.departmentId();
      untracked(() => this.reload());
    });
  }

  protected reload(): void {
    const id = ++this.seq;
    this.data.set(null);
    this.failed.set(false);
    this.api.listKpis({ year: this.year(), departmentId: this.scope.departmentId() ?? undefined }, quiet()).subscribe({
      next: (d) => { if (id === this.seq) this.data.set(d); },
      error: (e: unknown) => { if (id === this.seq) { this.off.set(isOff(e)); this.failed.set(!isOff(e)); } },
    });
  }
}

