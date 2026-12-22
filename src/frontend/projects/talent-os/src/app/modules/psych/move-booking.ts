import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MoveSlotDto, PsychologyService } from 'api';
import { UiButton, UiDrawer, UiEmptyState, UiToastService } from 'ui';
import { PSYCH_STYLES, kyivDayLong, kyivHm, kyivYmd } from './psych-common';

/** Перенесення запису психологом: вільний час цього ж спеціаліста в тому ж форматі. Імен клієнтів тут немає. */
@Component({
  selector: 'app-move-booking',
  imports: [TranslocoPipe, UiButton, UiDrawer, UiEmptyState],
  template: `
    <ui-drawer [title]="'psych.move.title' | transloco" [subtitle]="day(startsAt()) + ', ' + hm(startsAt())" (closed)="closed.emit()">
      <div class="stack">
        <p class="ui-mute small">{{ 'psych.move.hint' | transloco }}</p>
        @if (loading()) { <p class="ui-mute">{{ 'app.loading' | transloco }}</p> }
        @else if (failed()) {
          <p role="alert" data-test="move-failed">{{ 'psych.move.failed' | transloco }}
            <button uiButton size="sm" type="button" (click)="load()">{{ 'psych.move.retry' | transloco }}</button></p>
        } @else {
          @for (d of days(); track d.ymd) {
            <section class="card">
              <h3>{{ d.label }}</h3>
              <div class="row">
                @for (s of d.slots; track s.id) {
                  <button uiButton size="sm" type="button" [variant]="slotId() === s.id ? 'primary' : 'secondary'" [attr.aria-pressed]="slotId() === s.id"
                          (click)="slotId.set(s.id)" data-test="move-slot">{{ hm(s.startsAt) }}</button>
                }
              </div>
            </section>
          } @empty { <ui-empty-state icon="calendar" [title]="'psych.move.empty' | transloco" [description]="'psych.move.emptyHint' | transloco" /> }
        }
      </div>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="button" [disabled]="!slotId() || saving()" (click)="save()" data-test="move-save">{{ 'psych.move.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MoveBooking implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  readonly bookingId = input.required<string>();
  readonly startsAt = input.required<string>();
  readonly closed = output<void>();
  readonly saved = output<void>();

  protected readonly slots = signal<MoveSlotDto[]>([]);
  protected readonly loading = signal(true);
  protected readonly failed = signal(false);
  protected readonly saving = signal(false);
  protected readonly slotId = signal<string | null>(null);
  protected readonly hm = kyivHm;
  protected readonly day = kyivDayLong;
  protected readonly days = computed(() => {
    const byDay = new Map<string, MoveSlotDto[]>();
    for (const s of this.slots()) byDay.set(kyivYmd(s.startsAt), [...(byDay.get(kyivYmd(s.startsAt)) ?? []), s]);
    return [...byDay.entries()].map(([ymd, slots]) => ({ ymd, label: kyivDayLong(slots[0].startsAt), slots }));
  });

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.loading.set(true);
    this.failed.set(false);
    this.slotId.set(null);
    this.api.listPsychMoveSlots({ id: this.bookingId() }).subscribe({
      next: (s) => { this.slots.set(s); this.loading.set(false); },
      error: () => { this.loading.set(false); this.failed.set(true); },
    });
  }

  protected save(): void {
    const slotId = this.slotId();
    if (!slotId || this.saving()) return;
    this.saving.set(true);
    this.api.movePsychBookingByStaff({ id: this.bookingId(), body: { slotId } }).subscribe({
      next: () => { this.toast.success(this.i18n.translate('psych.move.done')); this.saved.emit(); },
      // Причину (час зайнято, запис уже неактивний) показує перехоплювач; список часу перечитуємо.
      error: () => { this.saving.set(false); this.load(); },
    });
  }
}
