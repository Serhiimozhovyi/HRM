import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiEmptyState, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { OnboardingFeatures } from '../onboarding/onboarding-features';

@Component({
  selector: 'app-dashboard',
  imports: [UiPageHeader, UiEmptyState, UiButton, RouterLink, TranslocoPipe],
  template: `
    <ui-page-header [title]="'dashboard.welcome' | transloco: { name: auth.user()?.name ?? '' }"
                    [subtitle]="'dashboard.subtitle' | transloco" />
    @if (showMyPlan()) {
      <section class="my-plan" data-test="home-my-plan">
        <div>
          <h2>{{ 'onboarding.my.title' | transloco }}</h2>
          <p>{{ 'dashboard.myPlanText' | transloco }}</p>
        </div>
        <div class="actions">
          <a uiButton variant="primary" routerLink="/my" data-test="home-my-plan-link">{{ 'dashboard.myPlanOpen' | transloco }}</a>
          @if (features.hasMentees()) { <a uiButton routerLink="/my/mentees">{{ 'nav.items.myMentees' | transloco }}</a> }
        </div>
      </section>
    } @else {
      <ui-empty-state icon="home" [title]="'dashboard.emptyTitle' | transloco" [description]="'dashboard.emptyText' | transloco" />
    }
  `,
  styles: `
    .my-plan { display: flex; justify-content: space-between; align-items: center; gap: 24px; background: linear-gradient(135deg, var(--ui-acc-2), var(--ui-bg)); border: 1px solid var(--ui-acc-3); border-radius: var(--ui-r-2); padding: 20px 24px; max-width: 900px; }
    h2 { font-size: 16px; font-weight: 600; margin: 0 0 4px; }
    p { margin: 0; color: var(--ui-ink-2); font-size: 13px; }
    .actions { display: flex; gap: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dashboard {
  protected readonly auth = inject(AuthService);
  protected readonly features = inject(OnboardingFeatures);
  /** «Мій план» на головній новачка й наставника: за дозволом і тоглом `onboarding.newcomer-cabinet`. */
  protected readonly showMyPlan = computed(() => this.auth.hasPermission(PERMISSIONS.onboardingMyPlan) && this.features.cabinetOn());
}
