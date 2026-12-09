import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiEmptyState } from 'ui';

@Component({
  selector: 'app-forbidden',
  imports: [UiEmptyState, UiButton, RouterLink, TranslocoPipe],
  template: `
    <ui-empty-state icon="shield" [title]="'auth.forbiddenTitle' | transloco" [description]="'auth.forbiddenText' | transloco">
      <a uiButton routerLink="/">{{ 'auth.toHome' | transloco }}</a>
    </ui-empty-state>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Forbidden {}
