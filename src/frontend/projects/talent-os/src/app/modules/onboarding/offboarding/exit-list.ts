import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, ExitListItemDto, OffboardingService, OrgService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { ONBOARDING_STYLES } from '../common';
import { EXIT_STATUSES, EXIT_STATUS_TONE } from './offboarding-common';
import { OffboardingFeatures } from './offboarding-features';

const PAGE_SIZE = 25;

/** «Звільнення»: список справ звільнення з фільтрами за статусом, підрозділом, періодом останнього дня й простроченням. */
@Component({
  selector: 'app-exit-list',
  imports: [
    UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiStatusBadge, UiEmptyState, RouterLink, TranslocoPipe, HasPermissionDirective, KyivDatePipe,
  ],
  template: `
    <ui-page-header [title]="'offboarding.list.title' | transloco" [subtitle]="'offboarding.list.subtitle' | transloco">
      <a *hasPermission="perms.offboardingAnalyticsRead" uiButton routerLink="/offboarding/analytics" data-test="to-analytics">{{ 'offboarding.nav.analytics' | transloco }}</a>
      <a *hasPermission="perms.onboardingTemplateRead" uiButton routerLink="/onboarding/templates" [queryParams]="{ process: 'offboarding' }" data-test="to-templates">{{ 'offboarding.nav.templates' | transloco }}</a>
      <a *hasPermission="perms.offboardingCaseManage" uiButton variant="primary" routerLink="new" data-test="case-new">{{ 'offboarding.list.create' | transloco }}</a>
    </ui-page-header>

    @if (!features.moduleOn()) {
      <ui-empty-state icon="info" [title]="'offboarding.off.title' | transloco" [description]="'offboarding.off.text' | transloco" />
    } @else {
      <div class="filters">
        <ui-form-field #st [label]="'onboarding.list.status' | transloco">
          <select [id]="st.controlId" (change)="setFilter('status', $any($event.target).value)" data-test="filter-status">
            <option value="">{{ 'onboarding.list.any' | transloco }}</option>
            @for (s of statuses; track s) { <option [value]="s">{{ 'offboarding.status.' + s | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (departments().length) {
          <ui-form-field #dp [label]="'onboarding.list.department' | transloco">
            <select [id]="dp.controlId" (change)="setFilter('departmentId', $any($event.target).value)" data-test="filter-department">
              <option value="">{{ 'onboarding.list.any' | transloco }}</option>
              @for (d of departments(); track d.id) { <option [value]="d.id">{{ d.name }}</option> }
            </select>
          </ui-form-field>
        }
        <ui-form-field #sf [label]="'offboarding.list.lastDayFrom' | transloco">
          <input [id]="sf.controlId" type="date" [value]="initial.from ?? ''" (change)="setFilter('from', $any($event.target).value)" data-test="filter-from" />
        </ui-form-field>
        <ui-form-field #stt [label]="'offboarding.list.lastDayTo' | transloco">
          <input [id]="stt.controlId" type="date" [value]="initial.to ?? ''" (change)="setFilter('to', $any($event.target).value)" data-test="filter-to" />
        </ui-form-field>
        <label class="check"><input type="checkbox" (change)="setFilter('overdue', $any($event.target).checked ? 'true' : '')" data-test="filter-overdue" />
          {{ 'onboarding.list.overdueOnly' | transloco }}</label>
      </div>

      <ui-data-table
        [caption]="'offboarding.list.title' | transloco" [columns]="columns" [rows]="rows()" [hasMore]="nextCursor() !== null"
        [loading]="loading()" [clickable]="true" [emptyTitle]="'offboarding.list.empty' | transloco"
        [emptyDescription]="'offboarding.list.emptyText' | transloco" [loadMoreLabel]="'onboarding.list.more' | transloco"
        [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)" (rowActivate)="open($any($event))">
        <ng-template uiCell="leaverName" let-row>
          <strong>{{ $any(row).leaverName }}</strong>
          @if ($any(row).managerMissing) { <span class="chip warn" data-test="row-manager-missing">{{ 'onboarding.list.noManager' | transloco }}</span> }
          @if ($any(row).orgDateDiffers) { <span class="chip warn" data-test="row-org-differs">{{ 'offboarding.list.orgDiffers' | transloco }}</span> }
          @if ($any(row).source === 'probation') { <span class="chip">{{ 'offboarding.source.probation' | transloco }}</span> }
        </ng-template>
        <ng-template uiCell="lastDay" let-row>{{ $any(row).lastDay | kyivDate }}</ng-template>
        <ng-template uiCell="reasonCategory" let-row>
          @if ($any(row).reasonCategory) { {{ 'offboarding.categories.' + $any(row).reasonCategory | transloco }} } @else { <span class="ui-mute">—</span> }
        </ng-template>
        <ng-template uiCell="status" let-row>
          <ui-status-badge [tone]="tone($any(row).status)">{{ 'offboarding.status.' + $any(row).status | transloco }}</ui-status-badge>
        </ng-template>
        <ng-template uiCell="progress" let-row>
          <span class="ui-mono">{{ $any(row).tasksDone }} / {{ $any(row).tasksTotal }}</span>
          @if ($any(row).overdue) { <ui-status-badge tone="bad">{{ 'onboarding.overdue' | transloco }}</ui-status-badge> }
        </ng-template>
      </ui-data-table>
    }
  `,
  styles: `${ONBOARDING_STYLES} .chip.warn { background: var(--ui-warn-2); color: var(--ui-warn); margin-left: 6px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitList implements OnInit {
  private readonly api = inject(OffboardingService);
  private readonly org = inject(OrgService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  protected readonly features = inject(OffboardingFeatures);

  protected readonly perms = PERMISSIONS;
  protected readonly statuses = EXIT_STATUSES;
  protected readonly rows = signal<ExitListItemDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly departments = signal<DepartmentDto[]>([]);
  private filters: { status?: string; departmentId?: string; from?: string; to?: string; overdue?: string } = {};

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`offboarding.list.columns.${k}`);
    return [
      { key: 'leaverName', header: t('leaver') }, { key: 'positionName', header: t('position') }, { key: 'departmentName', header: t('department') },
      { key: 'lastDay', header: t('lastDay'), mono: true }, { key: 'reasonCategory', header: t('category') }, { key: 'status', header: t('status') },
      { key: 'progress', header: t('progress') },
    ];
  })();

  private readonly route = inject(ActivatedRoute);
  /** Період з адреси (`?from=&to=`): перехід із віджета «Звільнення цього тижня» відкриває список з тим самим періодом. */
  protected readonly initial: { from?: string; to?: string } = (() => {
    const q = this.route.snapshot.queryParamMap;
    const ymd = (v: string | null) => (v && /^\d{4}-\d{2}-\d{2}$/.test(v) ? v : undefined);
    return { from: ymd(q.get('from')), to: ymd(q.get('to')) };
  })();

  ngOnInit(): void {
    this.filters = { ...this.filters, ...this.initial };
    void this.features.load();
    if (this.auth.hasPermission(PERMISSIONS.orgRead)) this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.load(true);
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load(true));
  }

  protected tone = (s: string) => EXIT_STATUS_TONE[s] ?? 'neutral';

  protected setFilter(key: keyof typeof this.filters, value: string): void {
    this.filters = { ...this.filters, [key]: value || undefined };
    this.load(true);
  }

  /** Keyset-пагінація; `reset` — з першої сторінки (змінено фільтр або прийшла подія). */
  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    this.loading.set(true);
    const f = this.filters;
    this.api.listExitCases({
      status: f.status, departmentId: f.departmentId, from: f.from, to: f.to,
      overdue: f.overdue === 'true' ? true : undefined, cursor: reset ? undefined : (this.nextCursor() ?? undefined), limit: PAGE_SIZE,
    }).subscribe({
      next: (page) => {
        this.rows.update((r) => (reset ? page.items : [...r, ...page.items]));
        this.nextCursor.set(page.nextCursor ?? null);
        this.loading.set(false);
      },
      error: (e) => { this.loading.set(false); if (e?.status === 404) void this.features.refresh(); },
    });
  }

  protected open(row: ExitListItemDto): void { void this.router.navigate(['/offboarding', row.id]); }
}
