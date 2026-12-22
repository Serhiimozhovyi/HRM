import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ExitCardDto, OffboardingService } from 'api';
import { UiButton, UiDateInput, UiDialog, UiFormField } from 'ui';
import { trimOrNull } from '../../common';

/**
 * Ручні підтвердження кадровика з реквізитами: «розрахунок проведено» (дата виплати, номер відомості) і «документи передано в особову справу».
 * Реквізити необов'язкові; сум тут немає.
 */
@Component({
  selector: 'app-exit-ack-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField, UiDateInput],
  template: `
    <ui-dialog [title]="'offboarding.actions.' + kind() + 'Title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <p class="msg">{{ 'offboarding.actions.' + kind() + 'Text' | transloco }}</p>
      <div class="form">
        @if (kind() === 'settlement') {
          <ui-form-field #so [label]="'offboarding.actions.settledOn' | transloco">
            <ui-date-input [inputId]="so.controlId" [value]="settledOn()" (valueChange)="settledOn.set($event)" data-test="ack-settled-on" />
          </ui-form-field>
        }
        <ui-form-field #rf [label]="'offboarding.actions.' + kind() + 'Ref' | transloco" [hint]="'offboarding.actions.' + kind() + 'RefHint' | transloco">
          <input [id]="rf.controlId" maxlength="64" (input)="reference.set($any($event.target).value)" data-test="ack-reference" />
        </ui-form-field>
      </div>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="ack-confirm">{{ 'offboarding.actions.' + kind() + 'Do' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.msg { margin: 0 0 12px; font-size: 13px; color: var(--ui-ink-2); } .form { display: flex; flex-direction: column; gap: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitAckDialog {
  readonly caseId = input.required<string>();
  readonly kind = input.required<'settlement' | 'archive'>();
  readonly saved = output<ExitCardDto>();
  readonly closed = output<void>();

  private readonly api = inject(OffboardingService);
  protected readonly settledOn = signal('');
  protected readonly reference = signal('');
  protected readonly busy = signal(false);

  protected submit(): void {
    if (this.busy()) return;
    this.busy.set(true);
    const id = this.caseId();
    const reference = trimOrNull(this.reference());
    const call = this.kind() === 'settlement'
      ? this.api.ackExitSettlement({ id, body: { fileId: null, settledOn: this.settledOn() || null, reference } })
      : this.api.ackExitArchive({ id, body: { reference } });
    call.subscribe({ next: (c) => { this.busy.set(false); this.saved.emit(c); }, error: () => this.busy.set(false) });
  }
}
