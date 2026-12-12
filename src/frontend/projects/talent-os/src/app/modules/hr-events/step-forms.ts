import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrEventActionsDto } from 'api';
import { UiButton, UiFormField } from 'ui';
import { EVENT_STYLES, kyivToday } from './hr-events-common';

export interface CompleteValue { reference: string | null; referenceDate: string | null; note: string | null }

/**
 * Форма «Позначити крок виконаним». Поля й обов'язковість — з серверних `actions` (номер, дата, примітка); клієнт лише не відправляє
 * явно порожнє обов'язкове поле, решту перевіряє сервер (422). Помилка пов'язана з полем через `aria-invalid` + `aria-describedby`.
 */
@Component({
  selector: 'app-complete-form',
  imports: [TranslocoPipe, UiButton, UiFormField],
  template: `
    <fieldset data-test="complete-form">
      <legend>{{ 'hrEvents.complete.title' | transloco: { step: stepName() } }}</legend>
      @if (waiting()) { <p class="small" data-test="complete-waiting">{{ 'hrEvents.complete.waiting' | transloco }}</p> }
      @if (actions().referenceRequired) {
        <ui-form-field #r [label]="('hrEvents.complete.reference.' + step()) | transloco" [required]="true">
          <input [id]="r.controlId" type="text" maxlength="64" [value]="reference()" (input)="reference.set($any($event.target).value); clear()"
                 [attr.aria-invalid]="bad() === 'reference' ? 'true' : null" [attr.aria-describedby]="bad() === 'reference' ? 'complete-error' : null" data-test="field-reference" />
        </ui-form-field>
      }
      @if (actions().referenceDateRequired) {
        <ui-form-field #d [label]="'hrEvents.complete.referenceDate' | transloco" [required]="true">
          <input [id]="d.controlId" type="date" [value]="referenceDate()" (input)="referenceDate.set($any($event.target).value); clear()"
                 [attr.aria-invalid]="bad() === 'referenceDate' ? 'true' : null" [attr.aria-describedby]="bad() === 'referenceDate' ? 'complete-error' : null" data-test="field-date" />
        </ui-form-field>
      }
      <ui-form-field #n [label]="(actions().noteRequired ? 'hrEvents.complete.noteRequired' : 'hrEvents.complete.note') | transloco" [required]="actions().noteRequired">
        <textarea [id]="n.controlId" rows="3" maxlength="2000" [value]="note()" (input)="note.set($any($event.target).value); clear()"
                  [attr.aria-invalid]="bad() === 'note' ? 'true' : null" [attr.aria-describedby]="bad() === 'note' ? 'complete-error' : null" data-test="field-note"></textarea>
      </ui-form-field>
      @if (message()) { <p class="err" id="complete-error" role="alert" data-test="complete-error">{{ message() }}</p> }
      <div class="row">
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="complete-save">{{ 'app.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="cancelled.emit()" data-test="complete-cancel">{{ 'app.cancel' | transloco }}</button>
      </div>
    </fieldset>
  `,
  styles: EVENT_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CompleteForm {
  readonly step = input.required<string>();
  readonly stepName = input.required<string>();
  readonly actions = input.required<HrEventActionsDto>();
  readonly waiting = input(false);
  readonly busy = input(false);
  /** Текст помилки сервера й поле, до якого вона належить. */
  readonly error = input('');
  readonly errorField = input<string | null>(null);
  readonly submitted = output<CompleteValue>();
  readonly cancelled = output<void>();

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly i18n = inject(TranslocoService);
  private readonly missingText = signal('');
  protected readonly reference = signal('');
  protected readonly referenceDate = signal(kyivToday());
  protected readonly note = signal('');
  private readonly local = signal<'reference' | 'referenceDate' | 'note' | null>(null);
  protected readonly bad = computed(() => this.local() ?? (this.errorField() as 'reference' | 'referenceDate' | 'note' | null));
  protected readonly message = computed(() => (this.local() ? this.missingText() : this.error()));

  constructor() {
    const injector = inject(Injector);
    afterNextRender(() => this.focusField(), { injector });
  }

  /** Вказує зовнішній компонент, коли сервер повернув помилку: фокус на поле з помилкою. */
  focusField(): void {
    const el = this.host.nativeElement;
    ((el.querySelector('[aria-invalid="true"]') ?? el.querySelector('input, textarea')) as HTMLElement | null)?.focus();
  }

  protected clear(): void { this.local.set(null); }

  protected submit(): void {
    const a = this.actions();
    const ref = this.reference().trim();
    const date = this.referenceDate();
    const note = this.note().trim();
    const miss = a.referenceRequired && !ref ? 'reference' : a.referenceDateRequired && !date ? 'referenceDate' : a.noteRequired && !note ? 'note' : null;
    if (miss) {
      this.local.set(miss);
      this.missingText.set(this.i18n.translate(MISSING[miss]));
      this.focusField();
      return;
    }
    this.local.set(null);
    this.submitted.emit({
      reference: a.referenceRequired ? ref : null,
      referenceDate: a.referenceDateRequired ? date : null,
      note: note || null,
    });
  }
}

/** Ключі текстів клієнтської перевірки (ті самі, що сервер повертає кодами). */
const MISSING: Record<'reference' | 'referenceDate' | 'note', string> = {
  reference: 'hrEvents.errors.reference_required', referenceDate: 'hrEvents.errors.reference_date_required', note: 'hrEvents.errors.note_required',
};
