import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CaseCardDto, OnboardingService } from 'api';
import { UiButton, UiIcon, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ONBOARDING_STYLES } from '../common';
import { ReasonDialog } from '../dialogs/reason-dialog';

/**
 * Виключення новачка з автоматизації (БВ-7): стан бачать усі, хто бачить справу; дії лише в кадровика справи (`canExcludeFromAutomation`).
 * Причину бекенд віддає кадровику й керівнику справи; решті лише факт.
 */
@Component({
  selector: 'app-case-automation',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiIcon, ReasonDialog],
  template: `
    @if (card().automationExclusion; as x) {
      <div class="notice warn" data-test="automation-excluded">
        <ui-icon name="alert" [size]="14" />
        <div class="grow">
          <strong>{{ 'onboarding.automation.excluded' | transloco: { date: (x.excludedAt | kyivDate) } }}</strong>
          @if (x.reason) { <div data-test="automation-reason">{{ 'onboarding.automation.reasonValue' | transloco: { reason: x.reason } }}</div> }
          <div class="ui-mute">{{ 'onboarding.automation.effect' | transloco }}</div>
          @if (!x.learningLinked) { <div class="ui-mute" data-test="automation-not-linked">{{ 'onboarding.automation.notLinked' | transloco }}</div> }
        </div>
        @if (card().canExcludeFromAutomation) {
          <button uiButton size="sm" type="button" [disabled]="busy()" (click)="dialog.set('resume')" data-test="automation-resume">{{ 'onboarding.automation.resume' | transloco }}</button>
        }
      </div>
    } @else if (card().canExcludeFromAutomation) {
      <div class="notice" data-test="automation-on">
        <ui-icon name="info" [size]="14" />
        <span class="grow">{{ 'onboarding.automation.on' | transloco }}</span>
        <button uiButton size="sm" type="button" [disabled]="busy()" (click)="dialog.set('exclude')" data-test="automation-exclude">{{ 'onboarding.automation.exclude' | transloco }}</button>
      </div>
    }

    @if (dialog() === 'exclude') {
      <app-reason-dialog [title]="'onboarding.automation.excludeTitle' | transloco" [message]="'onboarding.automation.excludeText' | transloco"
                         [label]="'onboarding.automation.reason' | transloco" [maxLength]="500" [confirmLabel]="'onboarding.automation.exclude' | transloco"
                         (confirmed)="exclude($event)" (closed)="dialog.set(null)" />
    }
    @if (dialog() === 'resume') {
      <app-reason-dialog [title]="'onboarding.automation.resumeTitle' | transloco" [message]="'onboarding.automation.resumeText' | transloco" [withText]="false"
                         [confirmLabel]="'onboarding.automation.resume' | transloco" (confirmed)="resume()" (closed)="dialog.set(null)" />
    }
  `,
  styles: `${ONBOARDING_STYLES} :host { display: block; margin-top: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CaseAutomation {
  readonly card = input.required<CaseCardDto>();
  /** Свіжа картка після дії. */
  readonly updated = output<CaseCardDto>();
  /** Дію не виконано (зокрема 409: стан уже змінили) — картку треба перечитати. */
  readonly stale = output<void>();

  private readonly api = inject(OnboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly dialog = signal<'exclude' | 'resume' | null>(null);
  protected readonly busy = signal(false);

  protected exclude(reason: string): void {
    this.run(this.api.excludeOnboardingFromAutomation({ id: this.card().id, body: { reason } }), 'onboarding.automation.excludedDone');
  }

  protected resume(): void { this.run(this.api.resumeOnboardingAutomation({ id: this.card().id }), 'onboarding.automation.resumedDone'); }

  private run(call: ReturnType<OnboardingService['resumeOnboardingAutomation']>, doneKey: string): void {
    this.dialog.set(null);
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: (c) => { this.busy.set(false); this.toast.success(this.i18n.translate(doneKey)); this.updated.emit(c); },
      error: () => { this.busy.set(false); this.stale.emit(); },
    });
  }
}
