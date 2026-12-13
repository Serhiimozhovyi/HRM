import { ChangeDetectionStrategy, Component, ElementRef, afterNextRender, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiDialog, UiFormField } from 'ui';

/**
 * Підтвердження дії з текстом (коментар рішення, причина скасування, примітка виконання) або без нього. */
@Component({
  selector: 'app-request-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="title()" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      @if (message()) { <p class="msg" data-test="dialog-message">{{ message() }}</p> }
      @if (withText()) {
        <ui-form-field #f [label]="label()" [required]="required()" [error]="missing() ? ('app.required' | transloco) : ''">
          <textarea [id]="f.controlId" rows="4" maxlength="2000" [attr.aria-invalid]="missing() ? 'true' : null" [attr.aria-describedby]="missing() ? f.controlId + '-error' : null" (input)="text.set($any($event.target).value)" data-test="dialog-text"></textarea>
        </ui-form-field>
      }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="dialog-cancel">{{ 'app.cancel' | transloco }}</button>
        <button uiButton [variant]="danger() ? 'danger' : 'primary'" type="button" (click)="confirm()" data-test="dialog-confirm">{{ confirmLabel() }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.msg { margin: 0; font-size: 13px; color: var(--ui-ink-2); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequestDialog {
  readonly title = input.required<string>();
  readonly message = input('');
  readonly label = input('');
  readonly confirmLabel = input.required<string>();
  readonly withText = input(true);
  readonly required = input(true);
  readonly danger = input(false);
  /** Необоротна дія (звільнення, видалення): початковий фокус на «Скасувати», а не на першій кнопці (F-602). */
  readonly focusCancel = input(false);

  readonly confirmed = output<string>();
  readonly closed = output<void>();

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly text = signal('');
  protected readonly missing = signal(false);

  constructor() {
    // Пастка фокуса діалогу ловить першу кнопку («Закрити»); для необоротних дій переносимо на «Скасувати».
    afterNextRender(() => {
      if (this.focusCancel()) this.host.nativeElement.querySelector<HTMLElement>('[data-test="dialog-cancel"]')?.focus();
    });
  }

  protected confirm(): void {
    const t = this.text().trim();
    if (this.withText() && this.required() && !t) { this.missing.set(true); return; }
    this.confirmed.emit(t);
  }
}
