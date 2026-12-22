import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { UiButton, UiPageHeader, UiTabs } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { RewardFeatures } from '../rewards/reward-features';
import { SalaryRangeImport } from './salary-range-import';
import { SalaryRangeList } from './salary-range-list';
import { SalaryStats } from './salary-stats';

/** Вилки окладів: перелік, завантаження з файлу, статистика. Кожна вкладка — за своїм дозволом. */
@Component({
  selector: 'app-salary-ranges-page',
  imports: [RouterLink, TranslocoPipe, UiButton, UiPageHeader, UiTabs, SalaryRangeList, SalaryRangeImport, SalaryStats],
  template: `
    <ui-page-header [title]="'salaryRanges.title' | transloco" [subtitle]="'salaryRanges.subtitle' | transloco">
      @if (rewards.on() && canReward) { <a uiButton routerLink="/compensation/rewards" data-test="rewards-link">{{ 'rewards.title' | transloco }}</a> }
    </ui-page-header>
    @if (tabs.length > 1) { <ui-tabs [tabs]="tabs" [selected]="tab()" idPrefix="salary-ranges" (selectedChange)="ls.set({ tab: $event })" /> }
    <div class="panel" [attr.role]="tabs.length > 1 ? 'tabpanel' : null" [id]="'salary-ranges-panel-' + tab()" [attr.aria-labelledby]="tabs.length > 1 ? 'salary-ranges-tab-' + tab() : null">
      @switch (tab()) {
        @case ('list') { <app-salary-range-list /> }
        @case ('import') { <app-salary-range-import /> }
        @case ('stats') { <app-salary-stats /> }
      }
    </div>
  `,
  styles: `.panel { padding-top: 14px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SalaryRangesPage {
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  protected readonly rewards = inject(RewardFeatures);
  protected readonly canReward = this.auth.hasPermission(PERMISSIONS.salaryRead);
  protected readonly ls = listState('salary-ranges-page');
  protected readonly tabs = ([['list', PERMISSIONS.salaryRead], ['import', PERMISSIONS.compImport], ['stats', PERMISSIONS.salaryStats]] as const)
    .filter(([, p]) => this.auth.hasPermission(p)).map(([key]) => ({ key, label: this.i18n.translate(`salaryRanges.tabs.${key}`) }));
  protected readonly tab = computed(() => this.tabs.find((t) => t.key === this.ls.v('tab'))?.key ?? this.tabs[0]?.key ?? '');
}
