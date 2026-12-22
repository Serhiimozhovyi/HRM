import { ChangeDetectionStrategy, Component, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiDialog, UiFormField } from 'ui';

/**
 * Універсальне підтвердження з необов'язковим або обов'язковим текстом: відхилення пункту, «не вийшов», «не потрібно».
 * `withText = false` — лише підтвердження.
 */
@Component({
  selector: 'app-reason-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="title()" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      @if (message()) { <p class="msg">{{ message() }}</p> }
      @if (withText()) {
        <ui-form-field #f [label]="label()" [required]="required()" [error]="missing() ? ('app.required' | transloco) : ''">
          <textarea [id]="f.controlId" rows="3" [attr.maxlength]="maxLength()" (input)="text.set($any($event.target).value)" data-test="reason-text"></textarea>
        </ui-form-field>
      }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton [variant]="danger() ? 'danger' : 'primary'" type="button" (click)="confirm()" data-test="reason-confirm">{{ confirmLabel() }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.msg { margin: 0; font-size: 13px; color: var(--ui-ink-2); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReasonDialog {
  readonly title = input.required<string>();
  readonly message = input('');
  readonly label = input('');
  readonly confirmLabel = input.required<string>();
  readonly withText = input(true);
  readonly required = input(true);
  readonly danger = input(false);
  readonly maxLength = input(2000);

  readonly confirmed = output<string>();
  readonly closed = output<void>();

  protected readonly text = signal('');
  protected readonly missing = signal(false);

  protected confirm(): void {
    const t = this.text().trim();
    if (this.withText() && this.required() && !t) { this.missing.set(true); return; }
    this.confirmed.emit(t);
  }
}
