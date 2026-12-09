import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CandidateListItemDto, RecruitingService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiFormField, UiPageHeader } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';

const PAGE_SIZE = 20;

@Component({
  selector: 'app-candidate-list',
  imports: [
    ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField,
    HasPermissionDirective, KyivDatePipe,
  ],
  template: `
    <ui-page-header [title]="'candidates.title' | transloco" [subtitle]="'candidates.subtitle' | transloco">
      <a *hasPermission="perms.candidateWrite" uiButton variant="primary" routerLink="new" data-test="new-candidate">
        {{ 'candidates.create' | transloco }}
      </a>
    </ui-page-header>

    <form class="search" (ngSubmit)="reload()">
      <ui-form-field #q [label]="'candidates.search' | transloco">
        <input [id]="q.controlId" [formControl]="search" type="search" data-test="search" />
      </ui-form-field>
      <button uiButton type="submit">{{ 'candidates.find' | transloco }}</button>
    </form>

    <ui-data-table
      [caption]="'candidates.title' | transloco"
      [columns]="columns"
      [rows]="rows()"
      [hasMore]="nextCursor() !== null"
      [loading]="loading()"
      [clickable]="true"
      [emptyTitle]="'candidates.empty' | transloco"
      [emptyDescription]="'candidates.emptyText' | transloco"
      [loadMoreLabel]="'candidates.loadMore' | transloco"
      [loadingLabel]="'app.loading' | transloco"
      (loadMore)="load()"
      (rowActivate)="open($any($event))"
    >
      <ng-template uiCell="phones" let-row>{{ $any(row).phones.join(', ') }}</ng-template>
      <ng-template uiCell="createdAt" let-row>{{ $any(row).createdAt | kyivDate }}</ng-template>
    </ui-data-table>
  `,
  styles: `.search { display: flex; gap: 8px; align-items: flex-end; margin-bottom: 12px; max-width: 520px; ui-form-field { flex: 1; } }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CandidateList implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly search = new FormControl('', { nonNullable: true });
  protected readonly rows = signal<CandidateListItemDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);

  protected readonly columns: UiColumn[] = ['fullName', 'email', 'phones', 'city', 'sourceCode', 'createdAt'].map((k) => ({
    key: k, header: this.i18n.translate(`candidates.columns.${k}`), mono: k === 'createdAt',
  }));

  ngOnInit(): void { this.load(); }

  protected reload(): void {
    this.rows.set([]);
    this.nextCursor.set(null);
    this.load();
  }

  protected load(): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.api.listCandidates({
      search: this.search.value.trim() || undefined, cursor: this.nextCursor() ?? undefined, limit: PAGE_SIZE,
    }).subscribe({
      next: (p) => {
        this.rows.update((r) => [...r, ...p.items]);
        this.nextCursor.set(p.nextCursor ?? null);
        this.loading.set(false);
      },
      error: () => this.loading.set(false),
    });
  }

  protected open(row: CandidateListItemDto): void {
    void this.router.navigate(['/recruiting/candidates', row.id]);
  }
}
