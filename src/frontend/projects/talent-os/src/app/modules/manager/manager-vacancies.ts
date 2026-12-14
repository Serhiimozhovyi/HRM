import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { ManagerCabinetService, VacanciesDto } from 'api';
import { UiEmptyState } from 'ui';
import { listState } from '../../core/list-state';
import { MANAGER_STYLES, ManagerScope, num } from './manager-common';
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
    @if (overdueOnly()) {
      <p class="ui-mute" data-test="vacancies-overdue-filter">{{ 'manager.vacancies.overdueOnly' | transloco }}</p>
    }
    @if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="vacancies-failed" />
    } @else if (data(); as d) {
      @if (shown().length === 0) {
        <ui-empty-state icon="briefcase" [title]="'manager.vacancies.empty' | transloco" [description]="'manager.vacancies.emptyText' | transloco" data-test="vacancies-empty" />
      } @else {
        <section class="card"><app-vacancy-table [rows]="shown()" [thresholds]="d.ageThresholds" (opened)="ls.opened($event)" /></section>
      }
    }
  `,
  styles: MANAGER_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerVacancies {
  private readonly api = inject(ManagerCabinetService);
  private readonly scope = inject(ManagerScope);
  /** Фільтр «лише мої» (`?mine=1`) лишається в адресі; після повернення з вакансії фокус — на її посилання. */
  protected readonly ls = listState('manager-vacancies');
  protected readonly data = signal<VacanciesDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly mine = signal(false);
  /** `?sla=overdue` — лише вакансії з простроченим SLA (посилання «Прострочено» з головної). */
  protected readonly overdueOnly = signal(false);
  protected readonly shown = computed(() => (this.data()?.items ?? []).filter((v) => !this.overdueOnly() || num(v.slaOverdue) > 0));
  private readonly route = inject(ActivatedRoute);

  constructor() {
    // Фільтри з адреси (`?mine=1&sla=overdue`) читаються з queryParamMap: зміна адреси на тій самій сторінці перечитує список.
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((qp) => {
      const mine = qp.get('mine') === '1';
      this.overdueOnly.set(qp.get('sla') === 'overdue');
      if (mine !== this.mine()) { this.mine.set(mine); if (this.loadedOnce) this.load(this.scope.departmentId()); }
    });
    effect(() => {
      const dep = this.scope.departmentId();
      untracked(() => this.load(dep));
    });
  }

  protected setMine(v: boolean): void {
    this.mine.set(v);
    this.ls.set({ mine: v });
    this.load(this.scope.departmentId());
  }

  private loadedOnce = false;
  private load(dep: string | null): void {
    this.loadedOnce = true;
    this.failed.set(false);
    this.api.getManagerVacancies({ departmentId: dep ?? undefined, mine: this.mine() || undefined }).subscribe({
      next: (v) => { this.data.set(v); this.ls.pageLoaded(true, false); },
      error: () => this.failed.set(true),
    });
  }
}
