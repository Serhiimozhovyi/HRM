import { ChangeDetectionStrategy, Component, forwardRef } from '@angular/core';
import { NG_VALIDATORS, NG_VALUE_ACCESSOR } from '@angular/forms';
import { UiParsedInput } from './parsed-input';

/** `9:05`, `09:05`, `0905`, `09.05` або `09:05:00` з сервера → `HH:mm`; неповний чи неіснуючий час → null. */
export function parseTime(text: string): string | null {
  const m = /^(\d{1,2})[:.](\d{2})(?::\d{2}(?:\.\d+)?)?$/.exec(text.trim()) ?? /^(\d{2})(\d{2})$/.exec(text.trim());
  return m && Number(m[1]) < 24 && Number(m[2]) < 60 ? `${m[1].padStart(2, '0')}:${m[2]}` : null;
}

/** Поле часу `гг:хх`, завжди 24 години. Замінює `<input type="time">`, який в англійському браузері показує AM/PM. Значення — `HH:mm` або `''`. */
@Component({
  selector: 'ui-time-input',
  template: `
    <input #field type="text" size="5" inputmode="numeric" autocomplete="off" maxlength="5" placeholder="гг:хх" class="time"
           [id]="inputId()" [value]="text()" [disabled]="isDisabled()"
           [attr.aria-invalid]="invalid() || showError() ? 'true' : null"
           [attr.aria-describedby]="showError() ? errorId : describedBy()"
           (input)="typed($event)" (blur)="blurred()" />
    @if (showError()) { <span class="err" role="alert" [id]="errorId">Введіть час як гг:хх, від 00:00 до 23:59</span> }
  `,
  styleUrl: './date-input.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  providers: [
    { provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => UiTimeInput), multi: true },
    { provide: NG_VALIDATORS, useExisting: forwardRef(() => UiTimeInput), multi: true },
  ],
})
export class UiTimeInput extends UiParsedInput {
  protected override parse(text: string): string | null { return parseTime(text); }
  protected override format(value: string): string { return value; }
  protected override mask(text: string): string {
    const t = text.replace(/[:.]{2,}/g, ':');
    return /^\d{2}$/.test(t) ? `${t}:` : t;
  }
}
