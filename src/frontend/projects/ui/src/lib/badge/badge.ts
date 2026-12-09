import { ChangeDetectionStrategy, Component, input } from '@angular/core';

export type UiBadgeTone = 'neutral' | 'accent' | 'ai' | 'ok' | 'warn' | 'bad';

@Component({
  selector: 'ui-status-badge',
  template: '<span class="dot" aria-hidden="true"></span><ng-content />',
  styleUrl: './badge.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '[class]': '"tone-" + tone()' },
})
export class UiStatusBadge {
  readonly tone = input<UiBadgeTone>('neutral');
}
