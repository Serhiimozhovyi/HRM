import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiEmptyState } from 'ui';

/** Показується, коли бекенд відповів 503 `psych_unavailable` / `psych_isolation_broken` (решта застосунку працює). */
@Component({
  selector: 'app-psych-unavailable',
  imports: [UiEmptyState, TranslocoPipe],
  template: `<ui-empty-state icon="alert" [title]="'psych.unavailable.title' | transloco" [description]="'psych.unavailable.text' | transloco" data-test="psych-unavailable" />`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychUnavailable {}
