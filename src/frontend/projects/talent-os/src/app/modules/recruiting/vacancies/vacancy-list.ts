import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingService, VacancyDto } from 'api';
import { UiBadgeTone, UiButton, UiCell, UiColumn, UiDataTable, UiPageHeader, UiSort, UiStatusBadge, sortRows } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { PERMISSIONS } from '../../../core/permissions';
import { listState } from '../../../core/list-state';
import { matches } from '../../../layout/keyboard-layout';
import { KyivDatePipe, UahPipe } from '../../../core/format/format.pipes';
import { advertSalaryText } from '../advert-salary';

interface Row extends VacancyDto { hired: number | null; active: number | null; fresh: number | null; overdue: number | null }
/** Кількості кандидатів — полями рядка, щоб таблиця сортувала їх як числа. Без права на кандидатів сервер їх не дає. */
const toRow = (v: VacancyDto): Row => {
  const p = v.pipeline;
  return { ...v, hired: p ? Number(p.hired) : null, active: p ? Number(p.active) : null, fresh: p ? Number(p.new) : null, overdue: p ? Number(p.overdue) : null };
};

const TONES: Record<string, UiBadgeTone> = { open: 'ok', closed: 'neutral' };

@Component({
  selector: 'app-vacancy-list',
  imports: [RouterLink, HasPermissionDirective, UiPageHeader, UiButton, UiDataTable, UiCell, UiStatusBadge, TranslocoPipe, KyivDatePipe, UahPipe],
  template: `
    <ui-page-header [title]="'vacancies.title' | transloco" [subtitle]="'vacancies.subtitle' | transloco">
      <a *hasPermission="perms.settingsWrite" uiButton variant="ghost" routerLink="/recruiting/stages" data-test="stages">{{ 'stages.link' | transloco }}</a>
    </ui-page-header>
    <div class="ui-filters">
      <input type="search" [value]="ls.v('q')" (input)="ls.set({ q: $any($event.target).value })" [placeholder]="'vacancies.find' | transloco" [attr.aria-label]="'vacancies.find' | transloco" data-test="find" />
      <div class="ui-seg" role="group" [attr.aria-label]="'vacancies.columns.status' | transloco">
        @for (s of statuses; track s) {
          <button type="button" [attr.aria-pressed]="ls.v('status') === s" (click)="ls.set({ status: s })" [attr.data-test]="'status-' + s">{{ 'vacancies.filter.' + s | transloco }} <span class="n">{{ countOf(s) }}</span></button>
        }
      </div>
      <select [attr.aria-label]="'vacancies.columns.department' | transloco" (change)="ls.set({ dep: $any($event.target).value })" data-test="dep">
        <option value="">{{ 'vacancies.allDepartments' | transloco }}</option>
        @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="ls.v('dep') === d.id">{{ d.name }}</option> }
      </select>
      @if (filtered()) { <button uiButton size="sm" variant="ghost" type="button" (click)="reset()" data-test="reset">{{ 'app.resetFilters' | transloco }}</button> }
    </div>
    <ui-data-table
      [sort]="sort()"
      (sortChange)="setSort($event)"
      [caption]="'vacancies.title' | transloco"
      [columns]="columns()"
      [rows]="shown()"
      [loading]="loading()"
      [clickable]="true"
      rowKey="id"
      [emptyTitle]="(filtered() ? 'app.nothingFound' : 'vacancies.empty') | transloco"
      [emptyDescription]="(filtered() ? 'app.nothingFoundText' : 'vacancies.emptyText') | transloco"
      [loadingLabel]="'app.loading' | transloco"
      (rowActivate)="open($any($event))"
    >
      <ng-template uiCell="salary" let-row>{{ ($any(row).salary ?? null) !== null ? ($any(row).salary | uah) : $any(row).salaryVisible ? ('requisitions.salaryNotSet' | transloco) : '' }}</ng-template>
      <ng-template uiCell="openings" let-row>@if ($any(row).hired !== null) { {{ $any(row).hired }} / }{{ $any(row).openings }}</ng-template>
      <ng-template uiCell="fresh" let-row>@if ($any(row).fresh) { <span class="pill" data-test="fresh">{{ $any(row).fresh }}</span> } @else { <span class="ui-mute">0</span> }</ng-template>
      <ng-template uiCell="overdue" let-row>@if ($any(row).overdue) { <ui-status-badge tone="bad" data-test="overdue">{{ $any(row).overdue }}</ui-status-badge> } @else { <span class="ui-mute">0</span> }</ng-template>
      <ng-template uiCell="advert" let-row>{{ advert($any(row)) }}</ng-template>
      <ng-template uiCell="status" let-row>
        <ui-status-badge [tone]="tone($any(row).status)">{{ 'vacancies.status.' + $any(row).status | transloco }}</ui-status-badge>
      </ng-template>
      <ng-template uiCell="openedAt" let-row>{{ $any(row).openedAt | kyivDate }}</ng-template>
    </ui-data-table>
  `,
  styles: `.pill { display: inline-block; min-width: 22px; padding: 1px 7px; border-radius: 999px; background: var(--ui-acc-2); color: var(--ui-acc); text-align: center; font-weight: 600; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VacancyList implements OnInit {
  protected readonly perms = PERMISSIONS;
  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);

  protected readonly ls = listState('vacancies', { status: 'open' });
  protected readonly statuses = ['open', 'closed', 'all'] as const;
  protected readonly rows = signal<Row[]>([]);
  protected readonly loading = signal(false);

  private readonly allColumns: UiColumn[] = ['title', 'department', 'openings', 'active', 'fresh', 'overdue', 'salary', 'advert', 'status', 'openedAt'].map((k) => ({
    key: k === 'department' ? 'departmentName' : k,
    header: this.i18n.translate(`vacancies.columns.${k}`),
    sortable: k !== 'advert' && k !== 'status',
    mono: k === 'openings' || k === 'active' || k === 'fresh' || k === 'overdue' || k === 'salary' || k === 'openedAt',
  }));

  /** Усі фільтри, крім статусу: від них рахуються кількості на перемикачі статусу. */
  private readonly matched = computed(() => this.rows().filter((r) =>
    (!this.ls.v('dep') || r.departmentId === this.ls.v('dep')) && (!this.ls.v('q').trim() || matches(`${r.title} ${r.departmentName}`, this.ls.v('q')))));
  protected readonly sort = computed<UiSort | null>(() => {
    const [key, dir] = this.ls.v('sort').split('.');
    return key ? { key, desc: dir === 'desc' } : null;
  });
  protected readonly shown = computed(() => sortRows(this.matched().filter((r) => this.ls.v('status') === 'all' || r.status === this.ls.v('status')), this.sort()));
  protected readonly filtered = computed(() => !!(this.ls.v('q') || this.ls.v('dep')) || this.ls.v('status') !== 'open');
  protected readonly departments = computed(() =>
    [...new Map(this.rows().map((r) => [r.departmentId, r.departmentName]))].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name, 'uk')));

  /**
   * Колонка «Оклад» — лише коли сервер дозволив оклад хоча б в одному рядку (org.salary.read на підрозділ).
   * «Вилка в оголошенні» (Q-282) — коли її задано хоча б в одному рядку; її бачать усі читачі вакансій.
   */
  protected readonly columns = computed<UiColumn[]>(() => {
    const rows = this.rows();
    const showSalary = rows.some((r) => r.salaryVisible);
    const showAdvert = rows.some((r) => advertSalaryText(this.i18n, r) !== '');
    const showPipeline = rows.some((r) => r.active !== null);
    // Статус у колонці потрібен, лише коли в переліку різні статуси.
    const hide = new Set([...(showSalary ? [] : ['salary']), ...(showAdvert ? [] : ['advert']), ...(showPipeline ? [] : ['active', 'fresh', 'overdue']), ...(this.ls.v('status') === 'all' ? [] : ['status'])]);
    return this.allColumns.filter((c) => !hide.has(c.key));
  });

  protected advert(row: VacancyDto): string { return advertSalaryText(this.i18n, row); }

  ngOnInit(): void {
    this.loading.set(true);
    this.api.listVacancies().subscribe({
      next: (v) => { this.rows.set(v.map(toRow)); this.loading.set(false); this.ls.pageLoaded(true, false); },
      error: () => this.loading.set(false),
    });
  }

  protected countOf(status: string): number { return this.matched().filter((r) => status === 'all' || r.status === status).length; }
  protected reset(): void { void this.ls.set({ q: '', dep: '', status: 'open' }); }
  protected setSort(s: UiSort | null): void { void this.ls.set({ sort: s ? `${s.key}.${s.desc ? 'desc' : 'asc'}` : '' }); }

  protected tone(status: string): UiBadgeTone { return TONES[status] ?? 'neutral'; }

  protected open(row: VacancyDto): void {
    this.ls.opened(row.id);
    void this.router.navigate(['/recruiting/vacancies', row.id]);
  }
}
