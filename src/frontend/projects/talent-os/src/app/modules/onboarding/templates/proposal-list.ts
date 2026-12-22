import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OnboardingService, TemplateProposalDto } from 'api';
import { UiBadgeTone, UiButton, UiCell, UiColumn, UiDataTable, UiFormField, UiPageHeader, UiStatusBadge } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ONBOARDING_STYLES } from '../common';

export const PROPOSAL_STATUSES = ['pending', 'accepted', 'rejected', 'withdrawn'];
export const PROPOSAL_TONE: Record<string, UiBadgeTone> = { pending: 'warn', accepted: 'ok', rejected: 'bad', withdrawn: 'neutral' };

/** «Пропозиції до планів адаптації»: керівник бачить свої, кадровик — пропозиції підрозділів своєї області (БВ-3, Q-370). */
@Component({
  selector: 'app-proposal-list',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiStatusBadge, HasPermissionDirective, KyivDatePipe],
  template: `
    <ui-page-header [title]="'onboarding.proposals.title' | transloco" [subtitle]="'onboarding.proposals.subtitle' | transloco">
      <a *hasPermission="perms.onboardingTemplateRead" uiButton variant="ghost" routerLink="/onboarding/templates">{{ 'onboarding.templates.title' | transloco }}</a>
      <a *hasPermission="perms.onboardingTemplatePropose" uiButton variant="primary" routerLink="/onboarding/template-proposals/new" data-test="proposal-new">{{ 'onboarding.proposals.create' | transloco }}</a>
    </ui-page-header>
    <div class="filters">
      <ui-form-field #st [label]="'onboarding.proposals.columns.status' | transloco">
        <select [id]="st.controlId" (change)="setStatus($any($event.target).value)" data-test="filter-status">
          <option value="">{{ 'onboarding.list.any' | transloco }}</option>
          @for (s of statuses; track s) { <option [value]="s">{{ 'onboarding.proposals.status.' + s | transloco }}</option> }
        </select>
      </ui-form-field>
    </div>
    <ui-data-table [caption]="'onboarding.proposals.title' | transloco" [columns]="columns" [rows]="rows()" [clickable]="true"
                   [emptyTitle]="'onboarding.proposals.empty' | transloco" [emptyDescription]="'onboarding.proposals.emptyText' | transloco"
                   [loadingLabel]="'app.loading' | transloco" (rowActivate)="open($any($event))">
      <ng-template uiCell="scope" let-row><strong>{{ $any(row).positionName ?? ('onboarding.proposals.anyPosition' | transloco) }}</strong><div class="ui-mute">{{ $any(row).departmentName }}</div></ng-template>
      <ng-template uiCell="proposedAt" let-row>{{ $any(row).proposedAt | kyivDate }}</ng-template>
      <ng-template uiCell="status" let-row>
        <ui-status-badge [tone]="tone[$any(row).status]">{{ 'onboarding.proposals.status.' + $any(row).status | transloco }}</ui-status-badge>
      </ng-template>
    </ui-data-table>
  `,
  styles: ONBOARDING_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProposalList implements OnInit {
  private readonly api = inject(OnboardingService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  protected readonly perms = PERMISSIONS;
  protected readonly statuses = PROPOSAL_STATUSES;
  protected readonly tone = PROPOSAL_TONE;
  protected readonly rows = signal<TemplateProposalDto[]>([]);

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`onboarding.proposals.columns.${k}`);
    return [{ key: 'scope', header: t('scope') }, { key: 'comment', header: t('comment') }, { key: 'proposedByName', header: t('author') },
      { key: 'proposedAt', header: t('date'), mono: true }, { key: 'status', header: t('status') }];
  })();

  ngOnInit(): void { this.setStatus(''); }

  protected setStatus(status: string): void { this.api.listTemplateProposals({ status: status || undefined }).subscribe((l) => this.rows.set(l.items)); }
  protected open(p: TemplateProposalDto): void { void this.router.navigate(['/onboarding/template-proposals', p.id]); }
}
