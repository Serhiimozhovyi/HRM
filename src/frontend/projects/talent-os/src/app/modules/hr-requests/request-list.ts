import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrRequestListItemDto, HrRequestsService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { RealtimeService } from '../../core/realtime/realtime.service';
import { HANDLER_PERMISSIONS, HR_STYLES, REQUEST_FIELDS, REQUEST_STATUSES, REQUEST_STATUS_TONE, quiet } from './hr-requests-common';
import { HrRequestsFeatures } from './hr-requests-features';

type View = 'mine' | 'queue' | 'all';
const PAGE_SIZE = 25;

/**
 * «Запити до HR»: вкладки «Мої» (мої запити), «Черга» (те, що я можу вирішити чи виконати) і «Усі» (область). Фільтри за видом, статусом
 * і «очікує відповіді»; чип строку (SLA).
 */
@Component({
  selector: 'app-request-list',
  imports: [
    UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiStatusBadge, UiEmptyState, RouterLink, TranslocoPipe, HasPermissionDirective, KyivDatePipe,
  ],
  template: `
    <ui-page-header [title]="'hrRequests.list.title' | transloco" [subtitle]="'hrRequests.list.subtitle' | transloco">
      <a *hasPermission="perms.hrRequestCreate" uiButton variant="primary" routerLink="/hr-requests/new" data-test="request-new">{{ 'hrRequests.list.create' | transloco }}</a>
    </ui-page-header>

    @if (off()) {
      <ui-empty-state icon="info" [title]="'hrRequests.off.title' | transloco" [description]="'hrRequests.off.text' | transloco" data-test="requests-off" />
    } @else {
      <div class="tabs" role="tablist">
        @for (v of views(); track v) {
          <button type="button" class="tab" role="tab" [attr.aria-selected]="view() === v" (click)="setView(v)" [attr.data-test]="'tab-' + v">{{ 'hrRequests.list.tabs.' + v | transloco }}</button>
        }
      </div>
      <div class="filters">
        <ui-form-field #ty [label]="'hrRequests.list.type' | transloco">
          <select [id]="ty.controlId" (change)="setFilter('type', $any($event.target).value)" data-test="filter-type">
            <option value="">{{ 'hrRequests.list.any' | transloco }}</option>
            @for (t of typeCodes; track t) { <option [value]="t">{{ 'hrRequests.types.' + t | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #st [label]="'hrRequests.list.status' | transloco">
          <select [id]="st.controlId" (change)="setFilter('status', $any($event.target).value)" data-test="filter-status">
            <option value="">{{ 'hrRequests.list.any' | transloco }}</option>
            @for (s of statuses; track s) { <option [value]="s">{{ 'hrRequests.status.' + s | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #aw [label]="'hrRequests.list.awaiting' | transloco">
          <select [id]="aw.controlId" (change)="setFilter('awaiting', $any($event.target).value)" data-test="filter-awaiting">
            <option value="">{{ 'hrRequests.list.any' | transloco }}</option>
            <option value="initiator">{{ 'hrRequests.awaiting.initiator' | transloco }}</option>
            <option value="handler">{{ 'hrRequests.awaiting.handler' | transloco }}</option>
          </select>
        </ui-form-field>
      </div>

      <ui-data-table
        [caption]="'hrRequests.list.title' | transloco" [columns]="columns" [rows]="rows()" [hasMore]="nextCursor() !== null"
        [loading]="loading()" [clickable]="true" [emptyTitle]="'hrRequests.list.empty' | transloco"
        [emptyDescription]="'hrRequests.list.emptyText' | transloco" [loadMoreLabel]="'hrRequests.list.more' | transloco"
        [loadingLabel]="'app.loading' | transloco" (loadMore)="load(false)" (rowActivate)="open($any($event))">
        <ng-template uiCell="number" let-row><span class="ui-mono" data-test="row-number">{{ $any(row).number }}</span></ng-template>
        <ng-template uiCell="typeName" let-row>
          {{ typeLabel($any(row).typeCode, $any(row).typeName) }}
          @if ($any(row).awaiting === 'initiator') { <span class="chip warn" data-test="row-awaiting">{{ 'hrRequests.awaiting.initiator' | transloco }}</span> }
          @else if ($any(row).awaiting === 'handler') { <span class="chip" data-test="row-awaiting">{{ 'hrRequests.awaiting.handler' | transloco }}</span> }
        </ng-template>
        <ng-template uiCell="subjectName" let-row>
          @if ($any(row).subjectName) { <strong>{{ $any(row).subjectName }}</strong><div class="mute small">{{ $any(row).positionName }}</div> } @else { <span class="mute">—</span> }
        </ng-template>
        <ng-template uiCell="status" let-row>
          <ui-status-badge [tone]="tone($any(row).status)">{{ 'hrRequests.status.' + $any(row).status | transloco }}</ui-status-badge>
          @if ($any(row).handlerUserId && ($any(row).status === 'in_approval' || $any(row).status === 'approved')) { <span class="chip" data-test="row-claimed">{{ 'hrRequests.list.claimed' | transloco }}</span> }
        </ng-template>
        <ng-template uiCell="dueOn" let-row>
          @if ($any(row).dueOn) { <span class="ui-mono">{{ $any(row).dueOn | kyivDate }}</span> } @else { <span class="mute">—</span> }
          @if ($any(row).overdue) { <ui-status-badge tone="bad" data-test="row-overdue">{{ 'hrRequests.overdue' | transloco }}</ui-status-badge> }
        </ng-template>
      </ui-data-table>
    }
  `,
  styles: HR_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequestList implements OnInit {
  private readonly api = inject(HrRequestsService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  private readonly features = inject(HrRequestsFeatures);

  protected readonly perms = PERMISSIONS;
  protected readonly statuses = REQUEST_STATUSES;
  protected readonly typeCodes = Object.keys(REQUEST_FIELDS);
  protected readonly view = signal<View>('mine');
  protected readonly views = signal<View[]>(['mine']);
  protected readonly rows = signal<HrRequestListItemDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly off = signal(false);
  private filters: { type?: string; status?: string; awaiting?: string } = {};
  private seq = 0;

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`hrRequests.list.columns.${k}`);
    return [
      { key: 'number', header: t('number') }, { key: 'typeName', header: t('type') }, { key: 'subjectName', header: t('subject') },
      { key: 'departmentName', header: t('department') }, { key: 'initiatorName', header: t('initiator') }, { key: 'status', header: t('status') },
      { key: 'dueOn', header: t('due'), mono: true },
    ];
  })();

  ngOnInit(): void {
    const isHandler = HANDLER_PERMISSIONS.some((p) => this.auth.hasPermission(p));
    this.views.set(isHandler ? ['mine', 'queue', 'all'] : ['mine']);
    // Обробник за замовчуванням потрапляє в чергу: вона його основна робота.
    if (isHandler) this.view.set('queue');
    this.load(true);
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load(true));
  }

  protected tone = (s: string) => REQUEST_STATUS_TONE[s] ?? 'neutral';

  protected typeLabel(code: string, fallback: string): string {
    const key = `hrRequests.types.${code}`;
    const text = this.i18n.translate(key);
    return text === key ? fallback : text;
  }

  protected setView(v: View): void {
    this.view.set(v);
    this.load(true);
  }

  protected setFilter(key: keyof typeof this.filters, value: string): void {
    this.filters = { ...this.filters, [key]: value || undefined };
    this.load(true);
  }

  /** Keyset-пагінація; `reset` — з першої сторінки (змінено вкладку чи фільтр або прийшла подія). */
  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    const seq = ++this.seq;
    this.loading.set(true);
    const f = this.filters;
    this.api.listHrRequests({
      view: this.view(), type: f.type, status: f.status, awaiting: f.awaiting,
      cursor: reset ? undefined : (this.nextCursor() ?? undefined), limit: PAGE_SIZE,
    }, quiet()).subscribe({
      next: (page) => {
        if (seq !== this.seq) return;
        this.rows.update((r) => (reset ? page.items : [...r, ...page.items]));
        this.nextCursor.set(page.nextCursor ?? null);
        this.loading.set(false);
      },
      error: (e) => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        if (e instanceof HttpErrorResponse && e.status === 404) { this.off.set(true); this.features.markOff(); }
      },
    });
  }

  protected open(row: HrRequestListItemDto): void { void this.router.navigate(['/hr-requests', row.id]); }
}
