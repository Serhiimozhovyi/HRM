import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CaseCardDto, OnboardingService, WelcomePreviewDto } from 'api';
import { UiButton, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ACTIVE_CASE, ONBOARDING_STYLES } from '../common';
import { OnboardingFeatures } from '../onboarding-features';

/** Вкладка «Welcome-лист»: перегляд тексту до відправки й ручна відправка (автоматична — за тоглом). */
@Component({
  selector: 'app-case-welcome',
  imports: [TranslocoPipe, UiButton, UiStatusBadge],
  template: `
    <section class="card">
      <div class="row">
        <h2 class="grow">{{ 'onboarding.welcome.title' | transloco }}</h2>
        @if (card().welcomeSentAt) {
          <ui-status-badge tone="ok" data-test="welcome-sent">{{ 'onboarding.welcome.sent' | transloco: { at: sentAt() } }}</ui-status-badge>
        }
        @if (card().welcomeOutdated) { <ui-status-badge tone="warn" data-test="welcome-outdated">{{ 'onboarding.welcome.outdated' | transloco }}</ui-status-badge> }
      </div>
      @if (features.welcomeAutoSend()) { <p class="ui-mute small">{{ 'onboarding.welcome.autoOn' | transloco }}</p> }

      @if (preview(); as p) {
        <dl>
          <dt>{{ 'onboarding.welcome.to' | transloco }}</dt><dd>{{ p.to || ('onboarding.welcome.noEmail' | transloco) }}</dd>
          <dt>{{ 'onboarding.welcome.subject' | transloco }}</dt><dd><strong>{{ p.subject }}</strong></dd>
        </dl>
        <pre class="letter" data-test="welcome-body">{{ p.body }}</pre>
        @if (!p.complete) { <p class="notice warn" data-test="welcome-incomplete">{{ 'onboarding.welcome.incomplete' | transloco }}</p> }
      } @else if (failed()) {
        <p class="ui-mute">{{ 'onboarding.welcome.loadFailed' | transloco }}</p>
      }

      @if (active()) {
        <div class="row">
          <button uiButton variant="primary" type="button" [disabled]="busy() || !canSend()" (click)="send()" data-test="welcome-send">
            {{ (card().welcomeSentAt ? 'onboarding.welcome.resend' : 'onboarding.welcome.send') | transloco }}
          </button>
          <button uiButton variant="ghost" type="button" (click)="load()">{{ 'onboarding.welcome.refresh' | transloco }}</button>
        </div>
      }
    </section>
  `,
  styles: `${ONBOARDING_STYLES} .small { font-size: 12px; margin: 0; } .letter { white-space: pre-wrap; font: 13px/1.55 var(--ui-sans); margin: 0; padding: 12px 14px; background: var(--ui-bg-2); border: 1px solid var(--ui-line); border-radius: var(--ui-r); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CaseWelcome implements OnInit {
  readonly card = input.required<CaseCardDto>();
  readonly changed = output<void>();

  private readonly api = inject(OnboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly date = new KyivDatePipe();
  protected readonly features = inject(OnboardingFeatures);
  protected readonly preview = signal<WelcomePreviewDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);

  protected readonly active = computed(() => ACTIVE_CASE.includes(this.card().status));
  protected readonly canSend = computed(() => !!this.preview()?.complete && !!this.preview()?.to);
  protected readonly sentAt = computed(() => this.date.transform(this.card().welcomeSentAt, true));

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.failed.set(false);
    this.api.getOnboardingWelcomeLetter({ id: this.card().id }).subscribe({
      next: (p) => this.preview.set(p),
      error: () => this.failed.set(true),
    });
  }

  protected send(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.sendOnboardingWelcomeLetter({ id: this.card().id }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('onboarding.welcome.done')); this.changed.emit(); this.load(); },
      error: () => this.busy.set(false),
    });
  }
}
