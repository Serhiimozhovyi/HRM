import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { UiIcon } from '../icon/icon';

/**
 * Позначка «AI» (violet, токен `--ui-ai`): результат дає AI, остаточне рішення за людиною.
 * Підказка (`title`) — «Пропозиція AI · <модель> · <час>», збирає той, хто використовує компонент.
 */
@Component({
  selector: 'ui-ai-badge',
  imports: [UiIcon],
  template: `<ui-icon name="sparkles" [size]="12" /><span>{{ label() }}</span>`,
  styles: `
    :host { display: inline-flex; align-items: center; gap: 4px; height: 20px; padding: 0 7px; border-radius: 999px;
      background: var(--ui-ai-2); color: var(--ui-ai); border: 1px solid var(--ui-ai-3); font: 600 11px var(--ui-sans); white-space: nowrap; }
  `,
  host: { '[attr.title]': 'tooltip() || null' },
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiAiBadge {
  readonly label = input('AI');
  readonly tooltip = input('');
}
