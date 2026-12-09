import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiBadgeTone, UiStatusBadge } from 'ui';

const TONES: Record<string, UiBadgeTone> = {
  draft: 'neutral',
  submitted: 'accent',
  approved: 'ok',
  rejected: 'bad',
};

@Component({
  selector: 'app-requisition-status',
  imports: [UiStatusBadge, TranslocoPipe],
  template: `<ui-status-badge [tone]="tone()">{{ 'requisitions.status.' + status() | transloco }}</ui-status-badge>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequisitionStatusBadge {
  readonly status = input.required<string>();
  protected readonly tone = computed(() => TONES[this.status()] ?? 'neutral');
}
