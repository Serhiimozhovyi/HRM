import { ChangeDetectionStrategy, Component, input } from '@angular/core';

let nextId = 0;

/**
 * Обгортка поля: підпис, підказка, помилка. Контроль проєктується всередину;
 * щоб пов'язати підпис, передайте `[id]="field.controlId"` через шаблонну змінну
 * (`<ui-form-field #f>` → `<input [id]="f.controlId">`).
 */
@Component({
  selector: 'ui-form-field',
  exportAs: 'uiFormField',
  template: `
    <label class="label" [for]="controlId">
      {{ label() }}@if (required()) {<span class="req" aria-hidden="true"> *</span>}
    </label>
    <ng-content />
    @if (hint() && !error()) {
      <span class="hint" [id]="controlId + '-hint'">{{ hint() }}</span>
    }
    @if (error()) {
      <span class="error" role="alert" [id]="controlId + '-error'">{{ error() }}</span>
    }
  `,
  styleUrl: './form-field.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiFormField {
  readonly label = input.required<string>();
  readonly hint = input('');
  readonly error = input('');
  readonly required = input(false);

  readonly controlId = `ui-field-${nextId++}`;
}
