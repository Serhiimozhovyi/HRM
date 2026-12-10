import { ChangeDetectionStrategy, Component, effect, inject, signal, untracked } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ManagerCabinetService, VacanciesDto } from 'api';
import { UiEmptyState } from 'ui';
import { MANAGER_STYLES, ManagerScope } from './manager-common';
import { VacancyTable } from './manager-tables';

/** «Вакансії» області з воронкою за етапами; фільтр «лише мої заявки». Перехід — на наявну сторінку вакансії. */
@Component({
  selector: 'app-manager-vacancies',
  imports: [TranslocoPipe, UiEmptyState, VacancyTable],
  template: `
    <div class="filters">
      <label class="check"><input type="checkbox" [checked]="mine()" (change)="setMine($any($event.target).checked)" data-test="filter-mine" />
        {{ 'manager.vacancies.mineOnly' | transloco }}</label>
    </div>
    @if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="vacancies-failed" />
    } @else if (data(); as d) {
      @if (d.items.length === 0) {
        <ui-empty-state icon="briefcase" [title]="'manager.vacancies.empty' | transloco" [description]="'manager.vacancies.emptyText' | transloco" data-test="vacancies-empty" />
      } @else {
        <section class="card"><app-vacancy-table [rows]="d.items" [thresholds]="d.ageThresholds" /></section>
      }
    }
  `,
  styles: MANAGER_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerVacancies {
  private readonly api = inject(ManagerCabinetService);
  private readonly scope = inject(ManagerScope);
  protected readonly data = signal<VacanciesDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly mine = signal(false);

  constructor() {
    effect(() => {
      const dep = this.scope.departmentId();
      untracked(() => this.load(dep));
    });
  }

  protected setMine(v: boolean): void {
    this.mine.set(v);
    this.load(this.scope.departmentId());
  }

  private load(dep: string | null): void {
    this.failed.set(false);
    this.api.getManagerVacancies({ departmentId: dep ?? undefined, mine: this.mine() || undefined }).subscribe({
      next: (v) => this.data.set(v),
      error: () => this.failed.set(true),
    });
  }
}
