import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OnboardingService } from 'api';
import { UiButton, UiToastService } from 'ui';

/** «Зустріч відбулась» для вибраної контрольної точки підопічного (F-104/3). Після успіху черга оновлюється без переходу. */
@Component({
  selector: 'app-meeting-action',
  imports: [TranslocoPipe, UiButton],
  template: `
    <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="held()" data-test="hq-meeting">
      {{ 'home.queue.common.meetingHeld' | transloco }}</button>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MeetingAction {
  readonly checkpointId = input.required<string>();
  readonly done = output<void>();
  private readonly api = inject(OnboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly busy = signal(false);

  protected held(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.markOnboardingMeeting({ id: this.checkpointId(), body: { heldAt: new Date().toISOString(), comment: null } }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('onboarding.checkpoints.heldDone')); this.done.emit(); },
      error: () => this.busy.set(false),
    });
  }
}
