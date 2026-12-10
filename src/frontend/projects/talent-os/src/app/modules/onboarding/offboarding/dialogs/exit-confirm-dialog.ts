import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ExitCardDto, OffboardingService } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';
import { trimOrNull } from '../../common';

/** Підтвердження керівника (крок 2): останній день і рекомендація щодо повторного найму; при «ні» коментар обов'язковий. */
@Component({
  selector: 'app-exit-confirm-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'offboarding.confirm.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <p class="msg">{{ 'offboarding.confirm.text' | transloco }}</p>
      <fieldset>
        <legend>{{ 'offboarding.confirm.rehire' | transloco }} <span class="req">*</span></legend>
        <div class="scale" role="radiogroup" [attr.aria-label]="'offboarding.confirm.rehire' | transloco">
          <label [class.on]="rehire() === 'yes'"><input type="radio" name="rehire" [checked]="rehire() === 'yes'" (change)="rehire.set('yes')" data-test="rehire-yes" /> {{ 'offboarding.rehire.yes' | transloco }}</label>
          <label [class.on]="rehire() === 'no'"><input type="radio" name="rehire" [checked]="rehire() === 'no'" (change)="rehire.set('no')" data-test="rehire-no" /> {{ 'offboarding.rehire.no' | transloco }}</label>
        </div>
        @if (!rehire() && attempted()) { <span class="err" role="alert">{{ 'app.required' | transloco }}</span> }
      </fieldset>
      <ui-form-field #cm [label]="'offboarding.confirm.comment' | transloco" [required]="rehire() === 'no'"
                     [error]="rehire() === 'no' && attempted() && !comment().trim() ? ('app.required' | transloco) : ''">
        <textarea [id]="cm.controlId" rows="3" maxlength="2000" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="confirm-comment"></textarea>
      </ui-form-field>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="confirm-submit">{{ 'offboarding.confirm.submit' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `
    .msg { margin: 0 0 12px; font-size: 13px; color: var(--ui-ink-2); }
    fieldset { border: 0; padding: 0; margin: 0 0 12px; display: flex; flex-direction: column; gap: 6px; }
    legend { font-size: 13px; font-weight: 500; padding: 0; margin-bottom: 6px; }
    .req { color: var(--ui-bad); }
    .scale { display: flex; gap: 6px; }
    .scale label { border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 5px 14px; cursor: pointer; font-size: 13px; display: flex; gap: 6px; align-items: center; }
    .scale label.on { background: var(--ui-acc-2); border-color: var(--ui-acc); color: var(--ui-acc); font-weight: 600; }
    .scale input { position: absolute; opacity: 0; pointer-events: none; }
    .scale label:focus-within { outline: 2px solid var(--ui-acc); outline-offset: 1px; }
    .err { font-size: 12px; color: var(--ui-bad); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitConfirmDialog {
  readonly card = input.required<ExitCardDto>();
  readonly saved = output<ExitCardDto>();
  readonly closed = output<void>();

  private readonly api = inject(OffboardingService);
  protected readonly rehire = signal('');
  protected readonly comment = signal('');
  protected readonly attempted = signal(false);
  protected readonly busy = signal(false);

  protected submit(): void {
    this.attempted.set(true);
    const r = this.rehire();
    if (!r || (r === 'no' && !this.comment().trim()) || this.busy()) return;
    this.busy.set(true);
    this.api.confirmExitByManager({ id: this.card().id, body: { rehire: r, comment: trimOrNull(this.comment()) } })
      .subscribe({ next: (c) => { this.busy.set(false); this.saved.emit(c); }, error: () => this.busy.set(false) });
  }
}
