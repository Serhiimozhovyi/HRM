import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingService, RequisitionDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiPageHeader } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe, UahPipe } from '../../../core/format/format.pipes';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { RequisitionStatusBadge } from '../requisition-status-badge';

const PAGE_SIZE = 20;

@Component({
  selector: 'app-requisition-list',
  imports: [
    UiPageHeader, UiButton, UiDataTable, UiCell, RouterLink, TranslocoPipe, HasPermissionDirective,
    RequisitionStatusBadge, KyivDatePipe, UahPipe,
  ],
  templateUrl: './requisition-list.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequisitionList implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  /** Довжина списку (`?pg=`) і фокус на відкритому рядку відновлюються після повернення з картки. */
  protected readonly ls = listState('requisitions');
  protected readonly statuses = ['', 'draft', 'submitted', 'approved', 'rejected'] as const;
  /** Номер запиту: відповідь на попередній фільтр не потрапляє в новий список. */
  private request = 0;
  protected readonly rows = signal<RequisitionDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);

  private readonly allColumns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`requisitions.columns.${k}`);
    return [
      { key: 'positionName', header: t('position') },
      { key: 'departmentName', header: t('department') },
      { key: 'managerName', header: t('manager') },
      { key: 'salary', header: t('salary'), mono: true },
      { key: 'status', header: t('status') },
      { key: 'createdAt', header: t('created'), mono: true },
    ];
  })();

  /** Колонка «Оклад» — лише коли сервер дозволив оклад хоча б в одному рядку (org.salary.read на підрозділ); без права колонки немає. */
  protected readonly columns = computed<UiColumn[]>(() =>
    this.rows().some((r) => r.salaryVisible) ? this.allColumns : this.allColumns.filter((c) => c.key !== 'salary'));

  ngOnInit(): void {
    this.load();
  }

  protected setStatus(status: string): void {
    if (status === this.ls.v('status')) return;
    void this.ls.set({ status });
    this.request++;
    this.rows.set([]);
    this.nextCursor.set(null);
    this.loading.set(false);
    this.load();
  }

  /** Keyset-пагінація: курсор із попередньої відповіді, рядки додаються до наявних. */
  protected load(): void {
    if (this.loading()) return;
    this.loading.set(true);
    const cursor = this.nextCursor() ?? undefined;
    const status = this.ls.v('status');
    const request = this.request;
    this.api.listRequisitions({ cursor, limit: PAGE_SIZE, ...(status ? { status } : {}) }).subscribe({
      next: (page) => {
        if (request !== this.request) return;
        this.rows.update((r) => [...r, ...page.items]);
        this.nextCursor.set(page.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(!cursor, !!page.nextCursor)) this.load();
      },
      error: () => { if (request === this.request) this.loading.set(false); },
    });
  }

  protected open(row: RequisitionDto): void {
    this.ls.opened(row.id);
    void this.router.navigate(['/recruiting/requisitions', row.id]);
  }
}
