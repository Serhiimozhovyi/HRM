import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningRequestDto } from 'api';
import { UiCell, UiColumn, UiDataTable, UiEmptyState, UiPageHeader, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { DEV_STYLES, quiet } from './development-common';
import { DevelopmentFeatures } from './development-features';

const TABS = ['new', 'assigned', 'returned'] as const;

/** «Запити на навчання» (`/development/requests`): погоджені запити HR, що чекають на адміністратора навчання; вкладки «Нові», «Призначено», «Повернено». */
@Component({
  selector: 'app-requests-page',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiDataTable, UiCell, UiEmptyState, UiStatusBadge],
  template: `
    <ui-page-header [title]="'development.requests.title' | transloco" [subtitle]="'development.requests.subtitle' | transloco" />
    @if (off()) {
      <ui-empty-state icon="info" [title]="'development.requests.off.title' | transloco" [description]="'development.requests.off.text' | transloco" data-test="requests-off" />
    } @else {
      <div class="tabs" role="tablist" [attr.aria-label]="'development.requests.title' | transloco">
        @for (t of tabs; track t) {
          <button type="button" class="tab" role="tab" [attr.aria-selected]="tab() === t" (click)="setTab(t)" [attr.data-test]="'tab-' + t">{{ 'development.requests.tabs.' + t | transloco }}</button>
        }
      </div>
      <ui-data-table
        [caption]="'development.requests.title' | transloco" [columns]="columns()" [rows]="rows()" [loading]="loading()" [clickable]="false"
        [emptyTitle]="'development.requests.empty' | transloco" [emptyDescription]="'development.requests.emptyText' | transloco" [loadingLabel]="'app.loading' | transloco">
        <ng-template uiCell="hrRequestNumber" let-row>
          <a [routerLink]="['/development/requests', $any(row).id]" data-test="request-link"><strong>{{ $any(row).hrRequestNumber }}</strong></a>
        </ng-template>
        <ng-template uiCell="personName" let-row>{{ $any(row).personName ?? '—' }}<div class="mute small">{{ $any(row).departmentName }}</div></ng-template>
        <ng-template uiCell="programTitle" let-row>{{ $any(row).programTitle }}@if ($any(row).provider) { <div class="mute small">{{ $any(row).provider }}</div> }</ng-template>
        <ng-template uiCell="format" let-row>{{ $any(row).format ? ('development.format.' + $any(row).format | transloco) : '—' }}</ng-template>
        <ng-template uiCell="dueOn" let-row>
          <span class="ui-mono">{{ $any(row).dueOn | kyivDate }}</span>
          @if ($any(row).overdue) { <ui-status-badge tone="bad" data-test="request-overdue">{{ 'development.requests.overdue' | transloco }}</ui-status-badge> }
        </ng-template>
      </ui-data-table>
    }
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequestsPage implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly i18n = inject(TranslocoService);
  private readonly features = inject(DevelopmentFeatures);

  protected readonly tabs = TABS;
  protected readonly tab = signal<(typeof TABS)[number]>('new');
  protected readonly rows = signal<LearningRequestDto[]>([]);
  protected readonly loading = signal(false);
  protected readonly off = signal(false);
  protected readonly columns = computed<UiColumn[]>(() => [
    { key: 'hrRequestNumber', header: this.i18n.translate('development.requests.columns.number'), width: '140px' },
    { key: 'personName', header: this.i18n.translate('development.requests.columns.person') },
    { key: 'programTitle', header: this.i18n.translate('development.requests.columns.program') },
    { key: 'format', header: this.i18n.translate('development.requests.columns.format'), width: '130px' },
    { key: 'dueOn', header: this.i18n.translate('development.requests.columns.due'), width: '170px' },
  ]);

  ngOnInit(): void { this.load(); }

  protected setTab(t: (typeof TABS)[number]): void { this.tab.set(t); this.load(); }

  private load(): void {
    this.loading.set(true);
    this.api.listLearningRequests({ status: this.tab() }, quiet()).subscribe({
      next: (p) => { this.rows.set(p.items); this.off.set(false); this.loading.set(false); },
      error: (e) => {
        this.loading.set(false);
        this.rows.set([]);
        if (e instanceof HttpErrorResponse && e.status === 404) { this.off.set(true); this.features.markOff(); }
      },
    });
  }
}
