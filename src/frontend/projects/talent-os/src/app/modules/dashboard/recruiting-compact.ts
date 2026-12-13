import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { ManagerCabinetService, VacanciesDto } from 'api';
import { UiButton } from 'ui';
import { ManagerScope, num, quiet } from '../manager/manager-common';

const ROWS = 3;

/**
 * Підбір на головній керівника (S2): компактно й лише за власними вакансіями (`getManagerVacancies({ mine: true })`).
 * Кожне число веде до відфільтрованого списку; без вакансій — один рядок замість порожніх плиток.
 */
@Component({
  selector: 'app-recruiting-compact',
  imports: [RouterLink, TranslocoPipe, UiButton],
  template: `
    <section class="rc" data-test="home-recruiting-compact" [attr.aria-label]="'dashboard.recruitingCompact.title' | transloco">
      <h2>{{ 'dashboard.recruitingCompact.title' | transloco }}</h2>
      @if (failed()) {
        <span class="ui-mute" role="alert" data-test="rc-error">{{ 'dashboard.recruitingCompact.error' | transloco }}</span>
        <button uiButton size="sm" type="button" (click)="load()">{{ 'dashboard.recruitingCompact.retry' | transloco }}</button>
      } @else if (data() !== null) {
        @if (rows().length === 0) {
          <span class="ui-mute" data-test="rc-empty">{{ 'dashboard.recruitingCompact.empty' | transloco }}</span>
        } @else {
          <a class="m" routerLink="/manager/vacancies" [queryParams]="{ mine: 1 }" data-test="rc-vacancies">
            <b class="ui-mono">{{ rows().length }}</b> {{ 'dashboard.recruitingCompact.vacancies' | transloco }}</a>
          <a class="m" routerLink="/manager/vacancies" [queryParams]="{ mine: 1 }" data-test="rc-applications">
            <b class="ui-mono">{{ applications() }}</b> {{ 'dashboard.recruitingCompact.applications' | transloco }}</a>
          @if (overdue() > 0) {
            <a class="m bad" routerLink="/manager/vacancies" [queryParams]="{ mine: 1, sla: 'overdue' }" data-test="rc-overdue">
              <b class="ui-mono">{{ overdue() }}</b> {{ 'dashboard.recruitingCompact.overdue' | transloco }}</a>
          }
          <span class="top">
            @for (v of top(); track v.vacancyId) { <a [routerLink]="['/recruiting/vacancies', v.vacancyId]" data-test="rc-vacancy">{{ v.title }}</a> }
          </span>
        }
      }
    </section>
  `,
  styles: `
    .rc { display: flex; align-items: baseline; flex-wrap: wrap; gap: 8px 20px; padding: 10px 16px; margin-bottom: 12px; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; margin: 0; }
    .m { color: var(--ui-ink); text-decoration: none; } .m:hover { text-decoration: underline; } .m b { font-size: 15px; }
    .bad b { color: var(--ui-bad); }
    .top { display: flex; gap: 14px; margin-left: auto; font-size: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RecruitingCompact implements OnInit {
  private readonly api = inject(ManagerCabinetService);
  private readonly scope = inject(ManagerScope);
  protected readonly data = signal<VacanciesDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly rows = computed(() => this.data()?.items ?? []);
  protected readonly applications = computed(() => this.rows().reduce((a, v) => a + num(v.applications), 0));
  protected readonly overdue = computed(() => this.rows().reduce((a, v) => a + num(v.slaOverdue), 0));
  protected readonly top = computed(() => [...this.rows()].sort((a, b) => num(b.slaOverdue) - num(a.slaOverdue)).slice(0, ROWS));

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.failed.set(false);
    this.api.getManagerVacancies({ departmentId: this.scope.departmentId() ?? undefined, mine: true }, quiet()).subscribe({
      next: (v) => this.data.set(v),
      error: () => this.failed.set(true),
    });
  }
}
