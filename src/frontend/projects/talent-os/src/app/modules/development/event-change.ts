import { ChangeDetectionStrategy, Component, computed, inject, input, linkedSignal, output, signal, untracked } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningEventDto } from 'api';
import { UiButton, UiDateInput, UiTimeInput, UiFormField, UiToastService } from 'ui';
import { kyivDay, kyivIso, kyivTime } from './kyiv-time';

export type EventChange = 'reschedule' | 'cancel';

/** Перенесення (нові дата й час, необов'язкова причина) або скасування (обов'язкова причина) заходу; кому піде повідомлення — сказано до підтвердження. */
@Component({
  selector: 'app-event-change',
  imports: [TranslocoPipe, UiButton, UiDateInput, UiTimeInput, UiFormField],
  template: `
    <form class="form" (submit)="$event.preventDefault(); submit()" data-test="evc">
      <h3>{{ ('development.events.change.' + mode()) | transloco }}</h3>
      <p class="muted">{{ ('development.events.change.' + mode() + 'Hint') | transloco: { n: event().participantsCount } }}</p>
      @if (mode() === 'reschedule') {
        <div class="row">
          <ui-form-field [label]="'development.events.f.day' | transloco" [required]="true" #fd>
            <ui-date-input [inputId]="fd.controlId" [value]="day()" (valueChange)="day.set($event)" data-test="evc-day" />
          </ui-form-field>
          <ui-form-field [label]="'development.events.f.from' | transloco" #ff>
            <ui-time-input [inputId]="ff.controlId" [value]="from()" (valueChange)="from.set($event)" data-test="evc-from" />
          </ui-form-field>
          <ui-form-field [label]="'development.events.f.to' | transloco" #ft>
            <ui-time-input [inputId]="ft.controlId" [value]="to()" (valueChange)="to.set($event)" data-test="evc-to" />
          </ui-form-field>
        </div>
      }
      <ui-form-field [label]="'development.events.change.reason' | transloco" [required]="mode() === 'cancel'" [hint]="'development.events.change.reasonHint' | transloco" #fr>
        <textarea [id]="fr.controlId" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)" data-test="evc-reason"></textarea>
      </ui-form-field>
      <div class="row">
        <button uiButton variant="primary" type="submit" [disabled]="busy() || !valid()" data-test="evc-submit">{{ ('development.events.change.' + mode()) | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="evc-close">{{ 'development.events.change.back' | transloco }}</button>
      </div>
    </form>
  `,
  styles: `
    .form { display: flex; flex-direction: column; gap: 12px; border: 1px solid var(--ui-line); border-radius: 8px; padding: 12px; margin: 8px 0; }
    .row { display: flex; gap: 12px; }
    h3 { margin: 0; }
    .muted { margin: 0; color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventChangeForm {
  readonly event = input.required<LearningEventDto>();
  readonly mode = input.required<EventChange>();
  readonly closed = output<void>();
  readonly done = output<LearningEventDto>();
  /** Захід змінив хтось інший (409): картка має перечитати його, введене лишається. */
  readonly stale = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);

  /** Початкові значення — один раз на захід: фонове оновлення картки не затирає введеного. */
  private readonly eventId = computed(() => this.event().id);
  private initial(value: (e: LearningEventDto) => string) {
    return linkedSignal({ source: this.eventId, computation: () => untracked(() => value(this.event())) });
  }
  protected readonly day = this.initial((e) => kyivDay(e.startsAt));
  protected readonly from = this.initial((e) => kyivTime(e.startsAt));
  protected readonly to = this.initial((e) => kyivTime(e.endsAt));
  protected readonly reason = signal('');
  protected readonly busy = signal(false);
  protected readonly valid = computed(() =>
    this.mode() === 'cancel' ? this.reason().trim().length > 0 : !!this.day() && !!this.from() && !!this.to() && this.to() > this.from());

  protected submit(): void {
    if (this.busy() || !this.valid()) return;
    const { id, version } = this.event();
    const reason = this.reason().trim();
    this.busy.set(true);
    const call = this.mode() === 'cancel'
      ? this.api.cancelTrainingEvent({ id, body: { reason, version } })
      : this.api.rescheduleTrainingEvent({ id, body: { startsAt: kyivIso(this.day(), this.from()), endsAt: kyivIso(this.day(), this.to()), durationHours: null, reason: reason || null, version } });
    call.subscribe({
      next: (e) => {
        this.busy.set(false);
        this.toast.success(this.t.translate(`development.events.change.${this.mode()}Done`));
        this.done.emit(e);
      },
      error: (e: unknown) => {
        this.busy.set(false);
        if (e instanceof HttpErrorResponse && e.status === 409) this.stale.emit();
      },
    });
  }
}
