import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AgendaItemDto, EngagementService } from 'api';
import { UiButton, UiDateInput, UiDialog, UiDrawer, UiFormField, UiTimeInput, UiToastService } from 'ui';
import { kyivDay, kyivIso, kyivTime } from '../development/kyiv-time';
import { FORM_STYLES, problemText, quiet } from './engagement-common';

const REMIND = ['', '0', '15', '60', '1440'];

/** Зустріч або задача особистого календаря: коли, де, нотатки, нагадування. Нотатки бачить лише власник. */
@Component({
  selector: 'app-agenda-form',
  imports: [TranslocoPipe, UiDrawer, UiDialog, UiButton, UiFormField, UiDateInput, UiTimeInput],
  template: `
    <ui-drawer [title]="(item() ? 'engagement.agenda.edit' : 'engagement.agenda.create') | transloco" [width]="560" (closed)="closed.emit()">
      <form id="agenda-form" class="form" (submit)="$event.preventDefault(); save()">
        <div class="ui-seg" role="group" [attr.aria-label]="'engagement.agenda.kind' | transloco">
          @for (k of ['meeting', 'task']; track k) { <button type="button" [attr.aria-pressed]="kind() === k" (click)="kind.set(k)" [attr.data-test]="'agenda-' + k">{{ 'engagement.agenda.' + k | transloco }}</button> }
        </div>
        <ui-form-field #t [label]="'engagement.agenda.title' | transloco" [required]="true" [error]="submitted() && !title().trim() ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" maxlength="200" [value]="title()" (input)="title.set($any($event.target).value)" data-test="agenda-title" />
        </ui-form-field>
        <ui-form-field #d [label]="(meeting() ? 'engagement.agenda.date' : 'engagement.agenda.due') | transloco" [required]="true" [error]="submitted() && !day() ? ('app.required' | transloco) : ''">
          <ui-date-input [inputId]="d.controlId" [value]="day()" (valueChange)="day.set($event)" data-test="agenda-day" />
        </ui-form-field>
        <div class="two">
          <ui-form-field #s [label]="(meeting() ? 'engagement.agenda.from' : 'engagement.agenda.at') | transloco" [required]="true" [error]="submitted() && !start() ? ('app.required' | transloco) : ''">
            <ui-time-input [inputId]="s.controlId" [value]="start()" (valueChange)="start.set($event)" data-test="agenda-start" />
          </ui-form-field>
          @if (meeting()) {
            <ui-form-field #e [label]="'engagement.agenda.to' | transloco" [required]="true" [error]="submitted() && endBad() ? ('engagement.agenda.endBad' | transloco) : ''">
              <ui-time-input [inputId]="e.controlId" [value]="end()" (valueChange)="end.set($event)" data-test="agenda-end" />
            </ui-form-field>
          }
        </div>
        @if (meeting()) {
          <ui-form-field #p [label]="'engagement.agenda.place' | transloco"><input [id]="p.controlId" maxlength="200" [value]="place()" (input)="place.set($any($event.target).value)" /></ui-form-field>
        }
        <ui-form-field #r [label]="'engagement.agenda.remind' | transloco">
          <select [id]="r.controlId" (change)="remind.set($any($event.target).value)" data-test="agenda-remind">
            @for (x of reminders(); track x) { <option [value]="x" [selected]="x === remind()">{{ known(x) ? ('engagement.agenda.r.' + (x || 'none') | transloco) : ('engagement.agenda.r.other' | transloco: { n: x }) }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #n [label]="'engagement.agenda.notes' | transloco" [hint]="'engagement.agenda.notesHint' | transloco">
          <textarea [id]="n.controlId" rows="6" maxlength="5000" [value]="notes()" (input)="notes.set($any($event.target).value)" data-test="agenda-notes"></textarea>
        </ui-form-field>
        @if (error()) { <p class="error" role="alert" data-test="agenda-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="agenda-form" [disabled]="busy()" data-test="agenda-save">{{ 'app.save' | transloco }}</button>
        @if (item(); as i) {
          <button uiButton type="button" [disabled]="busy()" (click)="toggleDone(i)" data-test="agenda-done">{{ (i.done ? 'engagement.agenda.reopen' : 'engagement.agenda.markDone') | transloco }}</button>
          <button uiButton variant="ghost" type="button" (click)="download(i)" data-test="agenda-ics">{{ 'engagement.agenda.file' | transloco }}</button>
          <button uiButton variant="ghost" type="button" (click)="removing.set(true)" data-test="agenda-delete">{{ 'engagement.delete' | transloco }}</button>
        } @else { <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button> }
      </div>
    </ui-drawer>
    @if (removing()) {
      <ui-dialog [title]="'engagement.agenda.deleteTitle' | transloco" (closed)="removing.set(false)">
        <p>{{ 'engagement.agenda.deleteText' | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="removing.set(false)">{{ 'app.back' | transloco }}</button>
        <button uiDialogActions uiButton variant="danger" type="button" [disabled]="busy()" (click)="remove()">{{ 'engagement.delete' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: FORM_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AgendaForm implements OnInit {
  readonly item = input<AgendaItemDto | null>(null);
  readonly date = input.required<string>();
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(EngagementService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly kind = signal('meeting');
  protected readonly title = signal('');
  protected readonly day = signal('');
  protected readonly start = signal('10:00');
  protected readonly end = signal('11:00');
  protected readonly place = signal('');
  protected readonly notes = signal('');
  protected readonly remind = signal('15');
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly removing = signal(false);
  protected readonly meeting = computed(() => this.kind() === 'meeting');
  protected readonly endBad = computed(() => this.meeting() && (!this.end() || this.end() <= this.start()));
  protected readonly known = (x: string): boolean => REMIND.includes(x);
  protected readonly reminders = computed(() => (this.known(this.remind()) ? REMIND : [...REMIND, this.remind()]));

  ngOnInit(): void {
    this.day.set(this.date());
    const i = this.item();
    if (!i) return;
    this.kind.set(i.kind); this.title.set(i.title); this.day.set(kyivDay(i.startsAt)); this.start.set(kyivTime(i.startsAt));
    if (i.endsAt) this.end.set(kyivTime(i.endsAt));
    this.place.set(i.place ?? ''); this.notes.set(i.notes); this.remind.set(i.remindMinutes === null ? '' : String(i.remindMinutes));
  }

  protected save(): void {
    this.submitted.set(true);
    if (!this.title().trim() || !this.day() || !this.start() || this.endBad()) return;
    const body = {
      kind: this.kind(), title: this.title().trim(), startsAt: kyivIso(this.day(), this.start()), endsAt: this.meeting() ? kyivIso(this.day(), this.end()) : null,
      place: this.meeting() ? this.place().trim() || null : null, notes: this.notes().trim() || null, remindMinutes: this.remind() === '' ? null : Number(this.remind()),
    };
    const i = this.item();
    this.run(i ? this.api.updateAgendaItem({ id: i.id, body }, quiet()) : this.api.createAgendaItem({ body }, quiet()), 'engagement.saved');
  }

  protected toggleDone(i: AgendaItemDto): void { this.run(this.api.setAgendaItemDone({ id: i.id, body: { done: !i.done } }, quiet()), 'engagement.saved'); }
  protected remove(): void { this.run(this.api.deleteAgendaItem({ id: this.item()!.id }, quiet()), 'engagement.deleted'); }

  private run(call: ReturnType<EngagementService['setAgendaItemDone']> | ReturnType<EngagementService['deleteAgendaItem']>, message: string): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    (call as ReturnType<EngagementService['deleteAgendaItem']>).subscribe({
      next: () => { this.toast.success(this.i18n.translate(message)); this.saved.emit(); },
      error: (e: unknown) => { this.busy.set(false); this.removing.set(false); this.error.set(problemText(this.i18n, e)); },
    });
  }

  protected download(i: AgendaItemDto): void {
    this.api.getAgendaCalendarFile({ id: i.id }, quiet()).subscribe({
      next: (body) => {
        const url = URL.createObjectURL(body as unknown as Blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'podiia.ics';
        a.click();
        URL.revokeObjectURL(url);
      },
      error: (e: unknown) => this.error.set(problemText(this.i18n, e)),
    });
  }
}
