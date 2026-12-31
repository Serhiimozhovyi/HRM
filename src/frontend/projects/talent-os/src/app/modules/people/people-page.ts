import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiEmptyState, UiPageHeader } from 'ui';
import { ManagerScope } from '../manager/manager-common';
import { ManagerTeam } from '../manager/manager-team';

/** Довідник працівників: уся область людини, без вибраного в кабінеті підрозділу. */
@Component({
  selector: 'app-people-page',
  imports: [TranslocoPipe, UiPageHeader, UiEmptyState, ManagerTeam],
  template: `
    <ui-page-header [title]="'people.title' | transloco" [subtitle]="'people.subtitle' | transloco" />
    @if (scope.off()) {
      <ui-empty-state icon="info" [title]="'people.off' | transloco" [description]="'manager.off.text' | transloco" data-test="people-off" />
    } @else {
      <app-manager-team [directory]="true" />
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PeoplePage {
  protected readonly scope = inject(ManagerScope);
}
