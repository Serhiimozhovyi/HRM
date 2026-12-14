import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingService, VacancyDto } from 'api';
import { UiBadgeTone, UiCell, UiColumn, UiDataTable, UiPageHeader, UiStatusBadge } from 'ui';
import { listState } from '../../../core/list-state';
import { KyivDatePipe, UahPipe } from '../../../core/format/format.pipes';
import { advertSalaryText } from '../advert-salary';

const TONES: Record<string, UiBadgeTone> = { open: 'ok', closed: 'neutral' };

@Component({
  selector: 'app-vacancy-list',
  imports: [UiPageHeader, UiDataTable, UiCell, UiStatusBadge, TranslocoPipe, KyivDatePipe, UahPipe],
  template: `
    <ui-page-header [title]="'vacancies.title' | transloco" [subtitle]="'vacancies.subtitle' | transloco" />
    <ui-data-table
      [caption]="'vacancies.title' | transloco"
      [columns]="columns()"
      [rows]="rows()"
      [loading]="loading()"
      [clickable]="true"
      rowKey="id"
      [emptyTitle]="'vacancies.empty' | transloco"
      [emptyDescription]="'vacancies.emptyText' | transloco"
      [loadingLabel]="'app.loading' | transloco"
      (rowActivate)="open($any($event))"
    >
      <ng-template uiCell="salary" let-row>{{ ($any(row).salary ?? null) !== null ? ($any(row).salary | uah) : $any(row).salaryVisible ? ('requisitions.salaryNotSet' | transloco) : '' }}</ng-template>
      <ng-template uiCell="advert" let-row>{{ advert($any(row)) }}</ng-template>
      <ng-template uiCell="status" let-row>
        <ui-status-badge [tone]="tone($any(row).status)">{{ 'vacancies.status.' + $any(row).status | transloco }}</ui-status-badge>
      </ng-template>
      <ng-template uiCell="openedAt" let-row>{{ $any(row).openedAt | kyivDate }}</ng-template>
    </ui-data-table>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VacancyList implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);

  private readonly ls = listState('vacancies');
  protected readonly rows = signal<VacancyDto[]>([]);
  protected readonly loading = signal(false);

  private readonly allColumns: UiColumn[] = ['title', 'department', 'openings', 'salary', 'advert', 'status', 'openedAt'].map((k) => ({
    key: k === 'department' ? 'departmentName' : k,
    header: this.i18n.translate(`vacancies.columns.${k}`),
    mono: k === 'openings' || k === 'salary' || k === 'openedAt',
  }));

  /**
   * Колонка «Оклад» — лише коли сервер дозволив оклад хоча б в одному рядку (org.salary.read на підрозділ).
   * «Вилка в оголошенні» (Q-282) — коли її задано хоча б в одному рядку; її бачать усі читачі вакансій.
   */
  protected readonly columns = computed<UiColumn[]>(() => {
    const rows = this.rows();
    const showSalary = rows.some((r) => r.salaryVisible);
    const showAdvert = rows.some((r) => advertSalaryText(this.i18n, r) !== '');
    return this.allColumns.filter((c) => (c.key !== 'salary' || showSalary) && (c.key !== 'advert' || showAdvert));
  });

  protected advert(row: VacancyDto): string { return advertSalaryText(this.i18n, row); }

  ngOnInit(): void {
    this.loading.set(true);
    this.api.listVacancies().subscribe({
      next: (v) => { this.rows.set(v); this.loading.set(false); this.ls.pageLoaded(true, false); },
      error: () => this.loading.set(false),
    });
  }

  protected tone(status: string): UiBadgeTone { return TONES[status] ?? 'neutral'; }

  protected open(row: VacancyDto): void {
    this.ls.opened(row.id);
    void this.router.navigate(['/recruiting/vacancies', row.id]);
  }
}
