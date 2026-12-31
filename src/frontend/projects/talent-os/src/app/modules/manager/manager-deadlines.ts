import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DeadlineDto, DeadlinesDto, ManagerCabinetService } from 'api';
import { UiEmptyState, UiFormField } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { AbsenceFreshness } from './manager-absence-parts';
import { MANAGER_STYLES, ManagerScope, quiet } from './manager-common';

const HORIZONS = [7, 14, 30, 60, 90];

/** Таблиця строків (ПІБ, вид строку, дата); без виду відсутності: «вихід з довгої відсутності» не розкриває її вид. */
@Component({
  selector: 'app-deadline-table',
  imports: [TranslocoPipe, KyivDatePipe, RouterLink],
  template: `
    <table class="t" data-test="deadline-table">
      <thead>
        <tr>
          <th scope="col">{{ 'manager.deadlines.columns.date' | transloco }}</th>
          <th scope="col">{{ 'manager.deadlines.columns.kind' | transloco }}</th>
          <th scope="col">{{ 'manager.deadlines.columns.name' | transloco }}</th>
          <th scope="col">{{ 'manager.deadlines.columns.position' | transloco }}</th>
          @if (!compact()) { <th scope="col">{{ 'manager.deadlines.columns.department' | transloco }}</th> }
        </tr>
      </thead>
      <tbody>
        @for (r of rows(); track $index) {
          <tr data-test="deadline-row" [attr.data-kind]="r.kind">
            <td class="mono">{{ r.date | kyivDate }}</td>
            <td>{{ 'manager.deadlines.kind.' + r.kind | transloco }}</td>
            <td>@if (r.personId) { <a [routerLink]="['/people', r.personId]" data-test="deadline-name">{{ r.fullName }}</a> } @else { <strong data-test="deadline-name">{{ r.fullName }}</strong> }</td>
            <td>{{ r.positionName }}</td>
            @if (!compact()) { <td>{{ r.departmentName }}</td> }
          </tr>
        }
      </tbody>
    </table>
  `,
  styles: MANAGER_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DeadlineTable {
  readonly rows = input.required<DeadlineDto[]>();
  readonly compact = input(false);
}

/** «Найближчі строки» (`/manager/deadlines`): горизонт 7–90 днів (за замовчуванням з налаштувань бекенда, 30). */
@Component({
  selector: 'app-manager-deadlines',
  imports: [TranslocoPipe, UiEmptyState, UiFormField, DeadlineTable, AbsenceFreshness],
  template: `
    <div class="filters">
      <ui-form-field #h [label]="'manager.deadlines.horizon' | transloco">
        <select [id]="h.controlId" (change)="setDays($any($event.target).value)" data-test="deadline-days">
          @for (d of horizons; track d) { <option [value]="d" [selected]="days() === d">{{ 'manager.deadlines.days' | transloco: { n: d } }}</option> }
        </select>
      </ui-form-field>
    </div>
    <app-absence-freshness [freshness]="data()?.dataFreshness?.absences ?? null" />
    @if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="deadlines-failed" />
    } @else if (data(); as d) {
      <section class="card">
        <h2>{{ 'manager.deadlines.title' | transloco }}<span class="chip">{{ d.items.length }}</span></h2>
        <p class="mute small">{{ 'manager.deadlines.subtitle' | transloco }}</p>
        @if (d.items.length === 0) {
          <p class="mute" data-test="deadlines-empty">{{ 'manager.deadlines.empty' | transloco }}. {{ 'manager.deadlines.emptyText' | transloco }}</p>
        } @else { <app-deadline-table [rows]="d.items" /> }
        @if (d.truncated) { <p class="notice" data-test="deadlines-truncated">{{ 'manager.deadlines.truncated' | transloco }}</p> }
      </section>
    }
  `,
  styles: MANAGER_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerDeadlines {
  private readonly api = inject(ManagerCabinetService);
  private readonly scope = inject(ManagerScope);
  protected readonly horizons = HORIZONS;
  protected readonly days = signal(30);
  protected readonly data = signal<DeadlinesDto | null>(null);
  protected readonly failed = signal(false);
  private seq = 0;

  constructor() {
    effect(() => {
      const dep = this.scope.departmentId();
      untracked(() => this.load(dep));
    });
  }

  protected setDays(v: string): void {
    this.days.set(Number(v) || 30);
    this.load(this.scope.departmentId());
  }

  private load(dep: string | null): void {
    const seq = ++this.seq;
    this.failed.set(false);
    this.api.getManagerDeadlines({ departmentId: dep ?? undefined, days: this.days() }, quiet()).subscribe({
      next: (r) => { if (seq === this.seq) this.data.set(r); },
      error: () => { if (seq === this.seq) { this.data.set(null); this.failed.set(true); } },
    });
  }
}
