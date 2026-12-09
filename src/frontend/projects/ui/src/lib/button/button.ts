import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

export type UiButtonVariant = 'primary' | 'secondary' | 'ghost' | 'danger';

/** `<button uiButton variant="primary">` або `<a uiButton>`. */
@Component({
  selector: 'button[uiButton], a[uiButton]',
  template: '<ng-content />',
  styleUrl: './button.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'ui-btn',
    '[class]': 'classes()',
  },
})
export class UiButton {
  readonly variant = input<UiButtonVariant>('secondary');
  readonly size = input<'md' | 'sm'>('md');

  protected readonly classes = computed(() => `ui-btn ui-btn--${this.variant()} ui-btn--${this.size()}`);
}
