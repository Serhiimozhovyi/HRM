import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OnboardingService, TemplateDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { PERMISSIONS } from '../../../core/permissions';
import { ONBOARDING_STYLES } from '../common';
import { ReasonDialog } from '../dialogs/reason-dialog';

/** «Шаблони адаптації»: список (посада / підрозділ / за замовчуванням), створення, архівація. */
@Component({
  selector: 'app-template-list',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiStatusBadge, HasPermissionDirective, ReasonDialog],
  template: `
    <ui-page-header [title]="'onboarding.templates.title' | transloco" [subtitle]="'onboarding.templates.subtitle' | transloco">
      <a uiButton routerLink="/onboarding/access-matrix" data-test="to-matrix">{{ 'onboarding.nav.matrix' | transloco }}</a>
      <label class="check"><input type="checkbox" (change)="toggleArchived($any($event.target).checked)" data-test="show-archived" /> {{ 'onboarding.templates.showArchived' | transloco }}</label>
      <a *hasPermission="perms.onboardingTemplateManage" uiButton variant="primary" routerLink="new" data-test="template-new">{{ 'onboarding.templates.create' | transloco }}</a>
    </ui-page-header>
    <ui-data-table [caption]="'onboarding.templates.title' | transloco" [columns]="columns" [rows]="rows()" [clickable]="true"
                   [emptyTitle]="'onboarding.templates.empty' | transloco" [loadingLabel]="'app.loading' | transloco" (rowActivate)="open($any($event))">
      <ng-template uiCell="name" let-row>
        <strong>{{ $any(row).name }}</strong>
        @if ($any(row).isDefault) { <span class="chip">{{ 'onboarding.templates.default' | transloco }}</span> }
      </ng-template>
      <ng-template uiCell="scope" let-row>{{ scope($any(row)) }}</ng-template>
      <ng-template uiCell="status" let-row>
        <ui-status-badge [tone]="$any(row).active ? 'ok' : 'neutral'">{{ ($any(row).active ? 'onboarding.templates.active' : 'onboarding.templates.archived') | transloco }}</ui-status-badge>
      </ng-template>
      <ng-template uiCell="actions" let-row>
        @if ($any(row).active && !$any(row).isDefault) {
          <button *hasPermission="perms.onboardingTemplateManage" uiButton size="sm" variant="ghost" type="button" (click)="$event.stopPropagation(); archiving.set($any(row))" data-test="template-archive">
            {{ 'onboarding.templates.archive' | transloco }}</button>
        }
      </ng-template>
    </ui-data-table>
    @if (archiving(); as t) {
      <app-reason-dialog [title]="'onboarding.templates.archiveTitle' | transloco" [message]="'onboarding.templates.archiveText' | transloco: { name: t.name }" [withText]="false"
                         [confirmLabel]="'onboarding.templates.archive' | transloco" [danger]="true" (confirmed)="archive(t)" (closed)="archiving.set(null)" />
    }
  `,
  styles: ONBOARDING_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TemplateList implements OnInit {
  private readonly api = inject(OnboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly router = inject(Router);
  protected readonly perms = PERMISSIONS;
  protected readonly rows = signal<TemplateDto[]>([]);
  protected readonly archiving = signal<TemplateDto | null>(null);
  private includeArchived = false;

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`onboarding.templates.columns.${k}`);
    return [{ key: 'name', header: t('name') }, { key: 'scope', header: t('scope') }, { key: 'itemCount', header: t('items'), mono: true },
      { key: 'status', header: t('status') }, { key: 'actions', header: '' }];
  })();

  ngOnInit(): void { this.load(); }

  protected scope(t: TemplateDto): string {
    if (t.isDefault) return this.i18n.translate('onboarding.templates.scopeDefault');
    const parts = [t.positionName, t.departmentId ? this.i18n.translate('onboarding.templates.scopeDepartment') : null].filter(Boolean);
    return parts.join(' · ') || '—';
  }

  protected toggleArchived(v: boolean): void { this.includeArchived = v; this.load(); }
  private load(): void { this.api.listOnboardingTemplates({ includeArchived: this.includeArchived || undefined }).subscribe((l) => this.rows.set(l)); }
  protected open(t: TemplateDto): void { void this.router.navigate(['/onboarding/templates', t.id]); }

  protected archive(t: TemplateDto): void {
    this.archiving.set(null);
    this.api.archiveOnboardingTemplate({ id: t.id }).subscribe(() => { this.toast.success(this.i18n.translate('onboarding.templates.archived')); this.load(); });
  }
}
