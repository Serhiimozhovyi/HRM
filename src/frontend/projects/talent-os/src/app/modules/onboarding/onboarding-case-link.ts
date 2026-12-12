import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { TranslocoPipe } from '@jsverse/transloco';
import { CaseListItemDto, OnboardingService } from 'api';
import { UiButton, UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { PERMISSIONS } from '../../core/permissions';
import { CASE_STATUS_TONE } from './common';

/**
 * Справа адаптації в картці прийнятого найму (F-014): пошук за `applicationId`.
 * Знайдено — посилання на план; успішний нуль — «Пов'язаної справи адаптації немає» і ручна справа в розділі адаптації
 * (без прив'язки до найму: API створення не приймає `applicationId`, R3-3); збій — «Повторити».
 * Без дозволу, при вимкненому модулі (404) чи відмові (403) блоку немає — наявність справи не розкриваємо.
 */
@Component({
  selector: 'app-onboarding-case-link',
  imports: [RouterLink, TranslocoPipe, UiStatusBadge, UiButton],
  template: `
    @if (state() !== 'hidden') {
      <section class="card" data-test="onboarding-link">
        <h2>{{ 'onboarding.link.title' | transloco }}</h2>
        @switch (state()) {
          @case ('found') {
            @if (item(); as c) {
              <p>
                <a [routerLink]="['/onboarding', c.id]" data-test="onboarding-link-a">{{ 'onboarding.link.open' | transloco }}</a>
                <ui-status-badge [tone]="tone(c.status)">{{ 'onboarding.status.' + c.status | transloco }}</ui-status-badge>
                <span class="ui-mute">{{ 'onboarding.link.plan' | transloco: { done: c.tasksDone, total: c.tasksTotal } }}</span>
              </p>
            }
          }
          @case ('none') {
            <p class="ui-mute" data-test="onboarding-link-none">{{ 'onboarding.link.none' | transloco }}</p>
            @if (canCreate) {
              <p class="ui-mute small">{{ 'onboarding.link.manualHint' | transloco }}</p>
              <p><a uiButton size="sm" routerLink="/onboarding/new" data-test="onboarding-link-manual">{{ 'onboarding.link.manual' | transloco }}</a></p>
            }
          }
          @case ('error') {
            <p class="ui-mute" role="alert" data-test="onboarding-link-error">{{ 'onboarding.link.error' | transloco }}</p>
            <p><button uiButton size="sm" type="button" (click)="load()" data-test="onboarding-link-retry">{{ 'peek.retry' | transloco }}</button></p>
          }
          @default { <p class="ui-mute">{{ 'onboarding.link.checking' | transloco }}</p> }
        }
      </section>
    }
  `,
  styles: `.card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; font-size: 13px; display: flex; flex-direction: column; gap: 8px; } h2 { font-size: 14px; font-weight: 600; margin: 0; } p { margin: 0; display: flex; gap: 10px; align-items: center; } .small { font-size: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OnboardingCaseLink implements OnInit {
  readonly applicationId = input.required<string>();
  private readonly api = inject(OnboardingService);
  private readonly auth = inject(AuthService);
  protected readonly item = signal<CaseListItemDto | null>(null);
  protected readonly state = signal<'hidden' | 'loading' | 'found' | 'none' | 'error'>('hidden');
  protected readonly canCreate = this.auth.hasPermission(PERMISSIONS.onboardingCaseManage);
  protected readonly tone = (s: string) => CASE_STATUS_TONE[s] ?? 'neutral';

  ngOnInit(): void {
    if (this.auth.hasPermission(PERMISSIONS.onboardingCaseRead)) this.load();
  }

  protected load(): void {
    this.state.set('loading');
    this.api.listOnboardingCases({ applicationId: this.applicationId(), limit: 1 }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (p) => {
        const c = p.items[0] ?? null;
        this.item.set(c);
        this.state.set(c ? 'found' : 'none');
      },
      error: (e: HttpErrorResponse) => {
        this.item.set(null);
        this.state.set(e.status === 403 || e.status === 404 ? 'hidden' : 'error');
      },
    });
  }
}
