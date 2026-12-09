import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiEmptyState, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';

@Component({
  selector: 'app-dashboard',
  imports: [UiPageHeader, UiEmptyState, TranslocoPipe],
  template: `
    <ui-page-header [title]="'dashboard.welcome' | transloco: { name: auth.user()?.name ?? '' }"
                    [subtitle]="'dashboard.subtitle' | transloco" />
    <ui-empty-state icon="home" [title]="'dashboard.emptyTitle' | transloco" [description]="'dashboard.emptyText' | transloco" />
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Dashboard {
  protected readonly auth = inject(AuthService);
}
