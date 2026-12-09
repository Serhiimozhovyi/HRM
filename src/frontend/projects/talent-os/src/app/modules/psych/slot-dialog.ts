import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychologyService } from 'api';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { FORMATS, PSYCH_STYLES, addDays, kyivInstant, kyivToday, num } from './psych-common';

/** Створення слотів: разовий слот або тижневий шаблон на період (БВ-1; сценарій 4 TDD). */
@Component({
  selector: 'app-slot-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="(mode() === 'pattern' ? 'psych.schedule.patternTitle' : 'psych.schedule.slotTitle') | transloco"
               [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      @if (mode() === 'pattern') {
        <fieldset class="days">
          <legend class="ui-mute small">{{ 'psych.schedule.weekdays' | transloco }}</legend>
          @for (d of weekdays; track d) {
            <label class="check"><input type="checkbox" [checked]="days().includes(d)" (change)="toggleDay(d)" [attr.data-test]="'weekday-' + d" />
              {{ 'psych.weekday.' + d | transloco }}</label>
          }
        </fieldset>
        <div class="row">
          <ui-form-field #f1 [label]="'psych.schedule.from' | transloco" [required]="true">
            <input [id]="f1.controlId" type="date" [value]="from()" (input)="from.set($any($event.target).value)" data-test="pattern-from" />
          </ui-form-field>
          <ui-form-field #f2 [label]="'psych.schedule.to' | transloco" [required]="true">
            <input [id]="f2.controlId" type="date" [value]="to()" (input)="to.set($any($event.target).value)" data-test="pattern-to" />
          </ui-form-field>
        </div>
        <ui-form-field #f3 [label]="'psych.schedule.times' | transloco" [hint]="'psych.schedule.timesHint' | transloco" [required]="true">
          <input [id]="f3.controlId" [value]="times()" (input)="times.set($any($event.target).value)" placeholder="09:00-13:00" data-test="pattern-times" />
        </ui-form-field>
        <ui-form-field #f4 [label]="'psych.schedule.duration' | transloco">
          <input [id]="f4.controlId" type="number" min="10" max="240" [value]="duration()" (input)="duration.set(+$any($event.target).value)" data-test="pattern-duration" />
        </ui-form-field>
      } @else {
        <div class="row">
          <ui-form-field #g1 [label]="'psych.schedule.date' | transloco" [required]="true">
            <input [id]="g1.controlId" type="date" [value]="from()" (input)="from.set($any($event.target).value)" data-test="slot-date" />
          </ui-form-field>
          <ui-form-field #g2 [label]="'psych.schedule.start' | transloco" [required]="true">
            <input [id]="g2.controlId" type="time" [value]="start()" (input)="start.set($any($event.target).value)" data-test="slot-start" />
          </ui-form-field>
          <ui-form-field #g3 [label]="'psych.schedule.end' | transloco" [required]="true">
            <input [id]="g3.controlId" type="time" [value]="end()" (input)="end.set($any($event.target).value)" data-test="slot-end" />
          </ui-form-field>
        </div>
      }
      <fieldset class="days">
        <legend class="ui-mute small">{{ 'psych.schedule.formats' | transloco }}</legend>
        @for (f of formats; track f) {
          <label class="check"><input type="checkbox" [checked]="chosen().includes(f)" (change)="toggleFormat(f)" [attr.data-test]="'format-' + f" />
            {{ 'psych.format.' + f | transloco }}</label>
        }
      </fieldset>
      <ng-container uiDialogActions>
        <button uiButton type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="!valid() || saving()" (click)="save()" data-test="slot-save">{{ 'psych.schedule.create' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `${PSYCH_STYLES} .days { border: 0; padding: 0; margin: 0; display: flex; gap: 12px; flex-wrap: wrap; align-items: center; } .check { display: flex; gap: 6px; align-items: center; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SlotDialog {
  readonly mode = input<'slot' | 'pattern'>('pattern');
  /** Для головного: слоти колеги; null — свої. */
  readonly staffId = input<string | null>(null);
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly weekdays = [1, 2, 3, 4, 5, 6, 7];
  protected readonly formats = FORMATS;
  protected readonly days = signal<number[]>([1, 3]);
  protected readonly chosen = signal<string[]>(['in_person', 'online']);
  protected readonly from = signal(addDays(kyivToday(), 1));
  protected readonly to = signal(addDays(kyivToday(), 30));
  protected readonly times = signal('09:00-13:00');
  protected readonly duration = signal(50);
  protected readonly start = signal('10:00');
  protected readonly end = signal('10:50');
  protected readonly saving = signal(false);

  protected toggleDay(d: number): void { this.days.update((l) => (l.includes(d) ? l.filter((x) => x !== d) : [...l, d].sort())); }
  protected toggleFormat(f: string): void { this.chosen.update((l) => (l.includes(f) ? l.filter((x) => x !== f) : [...l, f])); }

  protected valid(): boolean {
    if (this.chosen().length === 0) return false;
    return this.mode() === 'pattern'
      ? this.days().length > 0 && !!this.from() && !!this.to() && this.times().trim().length > 0 && this.duration() >= 10
      : !!this.from() && !!this.start() && !!this.end() && this.end() > this.start();
  }

  protected save(): void {
    if (!this.valid() || this.saving()) return;
    this.saving.set(true);
    const staffId = this.staffId();
    const fail = () => this.saving.set(false);
    if (this.mode() === 'pattern') {
      this.api.createPsychSlotPattern({
        body: {
          weekdays: this.days(), from: this.from(), to: this.to(), durationMin: this.duration(), formats: this.chosen(), staffId,
          times: this.times().split(/[,;\s]+/).filter(Boolean),
        },
      }).subscribe({
        next: (r) => { this.toast.success(this.i18n.translate('psych.schedule.patternDone', { created: num(r.created), skipped: num(r.skipped) })); this.saved.emit(); },
        error: fail,
      });
    } else {
      this.api.createPsychSlot({
        body: {
          startsAt: kyivInstant(this.from(), this.start()).toISOString(), endsAt: kyivInstant(this.from(), this.end()).toISOString(),
          formats: this.chosen(), staffId,
        },
      }).subscribe({ next: () => { this.toast.success(this.i18n.translate('psych.schedule.slotDone')); this.saved.emit(); }, error: fail });
    }
  }
}
