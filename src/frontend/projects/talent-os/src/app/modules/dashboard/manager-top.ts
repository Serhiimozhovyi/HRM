import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton } from 'ui';
import { ManagerInbox } from '../manager/manager-common';

/**
 * Перший рядок головної керівника (S2): «Мої рішення · N», «Прострочено · M» і «Кабінет керівника».
 * Числа — ті самі, що на сторінці «Вхідні» (`ManagerInbox.total/overdue`); їх виставляє спільне читання вхідних, яке робить і черга «Чекає мого рішення» (один запит); «Прострочено» відкриває «Вхідні» з фільтром.
 */
@Component({
  selector: 'app-manager-top',
  imports: [RouterLink, TranslocoPipe, UiButton],
  template: `
    <section class="mt" data-test="home-manager" [attr.aria-label]="'dashboard.managerTop.label' | transloco">
      <a class="tile" routerLink="/manager/inbox" data-test="home-manager-decisions">
        <span class="n ui-mono" data-test="home-manager-total">{{ total() ?? ('dashboard.managerTop.unknown' | transloco) }}</span>
        <span class="l">{{ 'dashboard.managerTop.decisions' | transloco }}</span>
      </a>
      @if (overdue() > 0) {
        <a class="tile bad" routerLink="/manager/inbox" [queryParams]="{ overdue: 1 }" data-test="home-manager-overdue">
          <span class="n ui-mono" data-test="home-manager-overdue-count">{{ overdue() }}</span>
          <span class="l">{{ 'dashboard.managerTop.overdue' | transloco }}</span>
        </a>
      } @else {
        <div class="tile none" data-test="home-manager-overdue-none">
          <span class="n ui-mono">{{ total() === null ? ('dashboard.managerTop.unknown' | transloco) : 0 }}</span>
          <span class="l">{{ 'dashboard.managerTop.overdueNone' | transloco }}</span>
        </div>
      }
      <div class="cab">
        <div>
          <strong>{{ 'dashboard.managerTop.cabinet' | transloco }}</strong>
          <span class="ui-mute small">{{ 'dashboard.managerTop.cabinetText' | transloco }}</span>
        </div>
        <a uiButton variant="primary" routerLink="/manager" data-test="home-manager-link">{{ 'dashboard.managerOpen' | transloco }}</a>
      </div>
    </section>
  `,
  styles: `
    .mt { display: grid; grid-template-columns: 1fr 1fr 1.4fr; gap: 12px; margin-bottom: 12px; }
    .tile { display: flex; align-items: center; gap: 14px; padding: 14px 18px; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); color: var(--ui-ink); text-decoration: none; }
    a.tile:hover { border-color: var(--ui-acc); box-shadow: var(--ui-shadow-1); }
    .n { font-size: 28px; font-weight: 600; line-height: 1; }
    .l { font-size: 13px; font-weight: 600; }
    .bad .n { color: var(--ui-bad); }
    .none { color: var(--ui-mute); }
    .cab { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 14px 18px; background: linear-gradient(135deg, var(--ui-acc-2), var(--ui-bg)); border: 1px solid var(--ui-acc-3); border-radius: var(--ui-r-2); }
    .cab div { display: flex; flex-direction: column; gap: 2px; }
    .small { font-size: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerTop {
  private readonly inbox = inject(ManagerInbox);
  protected readonly total = computed(() => this.inbox.total());
  protected readonly overdue = computed(() => this.inbox.overdue());
}
