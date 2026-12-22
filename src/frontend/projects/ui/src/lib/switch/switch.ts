import { ChangeDetectionStrategy, Component, input, model } from '@angular/core';

/** Перемикач (role="switch"), двосторонній зв'язок: `[(checked)]`. */
@Component({
  selector: 'ui-switch',
  template: `
    <button type="button" role="switch" [attr.aria-checked]="checked()" [attr.aria-label]="label()"
            [disabled]="disabled()" (click)="checked.set(!checked())">
      <span class="knob"></span>
    </button>
  `,
  styles: `
    button { width: 36px; height: 20px; border-radius: 999px; border: 0; padding: 2px; background: var(--ui-line-2); cursor: pointer; transition: background-color .12s; display: block; }
    button[aria-checked='true'] { background: var(--ui-acc-solid); }
    button:disabled { opacity: .5; cursor: not-allowed; }
    .knob { display: block; width: 16px; height: 16px; border-radius: 50%; background: #fff; box-shadow: var(--ui-shadow-1); transition: transform .12s; }
    button[aria-checked='true'] .knob { transform: translateX(16px); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiSwitch {
  readonly checked = model(false);
  readonly label = input.required<string>();
  readonly disabled = input(false);
}
