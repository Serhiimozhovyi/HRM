import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiEmptyState, UiIcon, UiStatusBadge } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { PERMISSIONS } from '../../core/permissions';
import { PsychFeatures } from './psych-features';

/** Оболонка робочого простору психолога: позначка «конфіденційний розділ» і власна підлегла навігація (екрани 01, 02 прототипу). */
@Component({
  selector: 'app-psych-layout',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, TranslocoPipe, UiIcon, UiStatusBadge, UiEmptyState, HasPermissionDirective],
  template: `
    <div class="bar">
      <strong class="ttl"><ui-icon name="heart" /> {{ 'psych.title' | transloco }}</strong>
      <ui-status-badge tone="warn" data-test="confidential">{{ 'psych.confidential' | transloco }}</ui-status-badge>
    </div>
    @if (!features.workspaceOn()) {
      <ui-empty-state icon="info" [title]="'psych.off.title' | transloco" [description]="'psych.off.text' | transloco" data-test="psych-off" />
    } @else {
      <nav class="tabs" [attr.aria-label]="'psych.title' | transloco">
        <a routerLink="/psych" routerLinkActive="on" [routerLinkActiveOptions]="{ exact: true }">{{ 'psych.nav.home' | transloco }}</a>
        <a routerLink="/psych/schedule" routerLinkActive="on">{{ 'psych.nav.schedule' | transloco }}</a>
        <a routerLink="/psych/consultations" routerLinkActive="on">{{ 'psych.nav.consultations' | transloco }}</a>
        <a routerLink="/psych/assessments" routerLinkActive="on" data-test="tab-assessments">{{ 'psych.nav.assessments' | transloco }}</a>
        <a routerLink="/psych/groups" routerLinkActive="on" data-test="tab-groups">{{ 'psych.nav.groups' | transloco }}</a>
        <a routerLink="/psych/materials" routerLinkActive="on" data-test="tab-materials">{{ 'psych.nav.materials' | transloco }}</a>
        <a routerLink="/psych/reports" routerLinkActive="on" data-test="tab-reports">{{ 'psych.nav.reports' | transloco }}</a>
        <a routerLink="/psych/access-log" routerLinkActive="on">{{ 'psych.nav.accessLog' | transloco }}</a>
        <a routerLink="/psych/profile" routerLinkActive="on">{{ 'psych.nav.profile' | transloco }}</a>
        <a *hasPermission="perms.psychStaffManage" routerLink="/psych/staff" routerLinkActive="on" data-test="tab-staff">{{ 'psych.nav.staff' | transloco }}</a>
      </nav>
      <router-outlet />
    }
  `,
  styles: `
    .bar { display: flex; align-items: center; gap: 12px; margin-bottom: 8px; }
    .ttl { display: inline-flex; gap: 6px; align-items: center; font-size: 13px; color: var(--ui-ink-2); }
    .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--ui-line); margin-bottom: 16px; }
    .tabs a { padding: 8px 12px; font-size: 13px; font-weight: 500; color: var(--ui-ink-2); text-decoration: none; border-bottom: 2px solid transparent; margin-bottom: -1px; }
    .tabs a.on { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
    .tabs a:hover { background: var(--ui-bg-3); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychLayout {
  protected readonly features = inject(PsychFeatures);
  protected readonly perms = PERMISSIONS;
}
