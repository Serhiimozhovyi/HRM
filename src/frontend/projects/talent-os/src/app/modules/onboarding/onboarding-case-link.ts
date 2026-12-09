import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { CaseListItemDto, OnboardingService } from 'api';
import { UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { PERMISSIONS } from '../../core/permissions';
import { CASE_STATUS_TONE } from './common';
import { HttpContext } from '@angular/common/http';

/** Посилання з картки найму на справу адаптації (після «Найнято»). Без дозволу чи при вимкненому модулі нічого не показує. */
@Component({
  selector: 'app-onboarding-case-link',
  imports: [RouterLink, TranslocoPipe, UiStatusBadge],
  template: `
    @if (item(); as c) {
      <section class="card" data-test="onboarding-link">
        <h2>{{ 'onboarding.link.title' | transloco }}</h2>
        <p>
          <a [routerLink]="['/onboarding', c.id]" data-test="onboarding-link-a">{{ 'onboarding.link.open' | transloco }}</a>
          <ui-status-badge [tone]="tone(c.status)">{{ 'onboarding.status.' + c.status | transloco }}</ui-status-badge>
          <span class="ui-mute">{{ 'onboarding.link.plan' | transloco: { done: c.tasksDone, total: c.tasksTotal } }}</span>
        </p>
      </section>
    }
  `,
  styles: `.card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; font-size: 13px; display: flex; flex-direction: column; gap: 8px; } h2 { font-size: 14px; font-weight: 600; margin: 0; } p { margin: 0; display: flex; gap: 10px; align-items: center; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OnboardingCaseLink implements OnInit {
  readonly applicationId = input.required<string>();
  private readonly api = inject(OnboardingService);
  private readonly auth = inject(AuthService);
  protected readonly item = signal<CaseListItemDto | null>(null);
  protected readonly tone = (s: string) => CASE_STATUS_TONE[s] ?? 'neutral';

  ngOnInit(): void {
    if (!this.auth.hasPermission(PERMISSIONS.onboardingCaseRead)) return;
    this.api.listOnboardingCases({ applicationId: this.applicationId(), limit: 1 }, new HttpContext().set(SILENT_ERRORS, true))
      .subscribe({ next: (p) => this.item.set(p.items[0] ?? null), error: () => undefined });
  }
}
