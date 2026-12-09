import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { UiIcon } from '../icon/icon';
import type { UiIconName } from '../icon/icons';

@Component({
  selector: 'ui-empty-state',
  imports: [UiIcon],
  template: `
    <span class="ico"><ui-icon [name]="icon()" [size]="20" /></span>
    <h3>{{ title() }}</h3>
    @if (description()) { <p>{{ description() }}</p> }
    <div class="actions"><ng-content /></div>
  `,
  styles: `
    :host { display: flex; flex-direction: column; align-items: center; text-align: center; gap: 6px; padding: 40px 16px; color: var(--ui-ink-2); }
    .ico { width: 40px; height: 40px; border-radius: 10px; display: grid; place-items: center; background: var(--ui-bg-3); color: var(--ui-mute); margin-bottom: 4px; }
    h3 { font-size: 14px; color: var(--ui-ink); }
    p { font-size: 13px; color: var(--ui-mute); max-width: 420px; }
    .actions:not(:empty) { margin-top: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiEmptyState {
  readonly title = input.required<string>();
  readonly description = input('');
  readonly icon = input<UiIconName>('file-text');
}
