import { ChangeDetectionStrategy, Component, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiDialog, UiFormField } from 'ui';

export interface ActionChoice { code: string; note: string }

/** Діалог «Опрацьовано» (резолюція) і «Не помилка» (причина): вибір зі списку й необов'язкова примітка. Примітка на сервері шифрується. */
@Component({
  selector: 'app-control-action-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="title()" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <ui-form-field #c [label]="label()" [required]="true" [error]="missing() ? ('hrControl.actions.required' | transloco) : ''">
        <select [id]="c.controlId" (change)="code.set($any($event.target).value)" data-test="dialog-code">
          <option value="">{{ 'hrControl.actions.choose' | transloco }}</option>
          @for (o of options(); track o) { <option [value]="o">{{ 'hrControl.resolutions.' + o | transloco }}</option> }
        </select>
      </ui-form-field>
      <ui-form-field #n [label]="'hrControl.actions.note' | transloco">
        <textarea [id]="n.controlId" rows="3" maxlength="2000" (input)="note.set($any($event.target).value)" data-test="dialog-note"></textarea>
      </ui-form-field>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="dialog-cancel">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" (click)="confirm()" data-test="dialog-confirm">{{ 'hrControl.actions.confirm' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ControlActionDialog {
  readonly title = input.required<string>();
  readonly label = input.required<string>();
  readonly options = input.required<readonly string[]>();

  readonly confirmed = output<ActionChoice>();
  readonly closed = output<void>();

  protected readonly code = signal('');
  protected readonly note = signal('');
  protected readonly missing = signal(false);

  protected confirm(): void {
    if (!this.code()) { this.missing.set(true); return; }
    this.confirmed.emit({ code: this.code(), note: this.note().trim() });
  }
}
