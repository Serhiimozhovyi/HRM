import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningMonthlyReportDto, LearningMonthlyReportListDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { kyivDay } from './kyiv-time';

/**
 * Місячні звіти обов'язкового навчання (ТЗ 8, БВ-19): формує джоба 1-го числа о 08:00, після виправлення даних — нова версія (Q-295). Файл — про всю компанію:
 * завантажити його може лише область «все»; сформувати вручну — ще й `development.events.manage`.
 */
@Component({
  selector: 'app-monthly-reports',
  imports: [TranslocoPipe, RouterLink, KyivDatePipe, UiFormField, UiPageHeader, UiEmptyState, UiButton, UiStatusBadge],
  template: `
    <ui-page-header [title]="'development.reports.title' | transloco" [subtitle]="'development.reports.subtitle' | transloco">
      <a routerLink="/development/dashboard">{{ 'development.dashboard.title' | transloco }}</a>
    </ui-page-header>
    @if (off()) {
      <ui-empty-state icon="graduation" [title]="'development.reports.title' | transloco" [description]="'development.events.off' | transloco" data-test="mr-off" />
    } @else if (failed()) {
      <ui-empty-state icon="graduation" [title]="'development.fact.failedTitle' | transloco" [description]="'development.fact.failedText' | transloco" data-test="mr-failed" />
    } @else if (list(); as l) {
      @if (l.canGenerate) {
        <form class="bar" (submit)="$event.preventDefault(); generate()">
          <ui-form-field #fld1 [label]="'development.reports.month' | transloco">
            <select [id]="fld1.controlId" (change)="month.set($any($event.target).value)" data-test="mr-month">@for (m of months; track m) { <option [value]="m" [selected]="m === month()">{{ label(m) }}</option> }</select>
          </ui-form-field>
          <button uiButton type="submit" [disabled]="busy()" data-test="mr-generate">{{ 'development.reports.generate' | transloco }}</button>
        </form>
      }
      @if (!l.canDownload) { <p class="muted" data-test="mr-narrow">{{ 'development.reports.narrow' | transloco }}</p> }
      @if (l.items.length) {
        <table class="grid" data-test="mr-list">
          <thead><tr>
            <th scope="col">{{ 'development.reports.month' | transloco }}</th><th scope="col">{{ 'development.reports.version' | transloco }}</th>
            <th scope="col">{{ 'development.reports.at' | transloco }}</th>@if (l.canDownload) { <th scope="col">{{ 'development.reports.totals' | transloco }}</th><th></th> }
          </tr></thead>
          <tbody>
            @for (r of l.items; track r.month + r.version) {
              <tr>
                <td>{{ label(r.month) }}</td>
                <td>{{ r.version }} @if (r.corrected) { <ui-status-badge tone="accent">{{ 'development.reports.corrected' | transloco }}</ui-status-badge> }</td>
                <td>{{ r.generatedAt | kyivDate: true }}@if (!r.byJob) { <span class="muted"> · {{ 'development.reports.manual' | transloco }}</span> }</td>
                @if (l.canDownload) {
                  <td>@if (r.totals; as t) { {{ 'development.reports.totalsText' | transloco: { done: t.done, events: t.events, people: t.stat.attendedPeople, n: t.stat.attendedParticipations, briefings: t.briefings } }} }</td>
                  <td><button uiButton variant="ghost" size="sm" type="button" [disabled]="busy()" (click)="download(r)" [attr.aria-label]="'development.reports.downloadOf' | transloco: { month: label(r.month), version: r.version }"
                              data-test="mr-download">{{ 'development.reports.download' | transloco }}</button></td>
                }
              </tr>
            }
          </tbody>
        </table>
      } @else {
        <ui-empty-state icon="graduation" [title]="'development.reports.emptyTitle' | transloco" [description]="'development.reports.emptyText' | transloco" data-test="mr-empty" />
      }
    }
  `,
  styles: `
    .bar { display: flex; gap: 12px; align-items: end; margin-bottom: 16px; }
    .muted { color: var(--ui-mute); }
    .grid { width: 100%; border-collapse: collapse; font-size: 13px; }
    .grid th, .grid td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); text-align: left; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MonthlyReports {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);

  protected readonly list = signal<LearningMonthlyReportListDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly off = signal(false);
  protected readonly busy = signal(false);
  /** Закриті місяці, від останнього. */
  protected readonly months = lastMonths(kyivDay(new Date().toISOString()), 12);
  protected readonly month = signal(this.months[0]);

  constructor() { this.load(); }

  protected label(month: string): string { return `${month.slice(5)}.${month.slice(0, 4)}`; }

  protected generate(): void {
    this.busy.set(true);
    this.api.regenerateMonthlyTrainingReport({ month: this.month() }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.t.translate('development.reports.generated')); this.load(); },
      error: () => this.busy.set(false),
    });
  }

  protected download(r: LearningMonthlyReportDto): void {
    this.busy.set(true);
    this.api.downloadMonthlyTrainingReport({ month: r.month, version: Number(r.version) }).subscribe({
      next: (body) => {
        this.busy.set(false);
        const url = URL.createObjectURL(body as unknown as Blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = `training-${r.month}-v${r.version}.xlsx`;
        a.click();
        URL.revokeObjectURL(url);
      },
      error: () => this.busy.set(false),
    });
  }

  private load(): void {
    this.api.listMonthlyTrainingReports().subscribe({
      next: (l) => { this.list.set(l); this.failed.set(false); },
      error: (e: unknown) => { if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); else this.failed.set(true); },
    });
  }
}

/** `yyyy-MM` попередніх місяців відносно дня `yyyy-MM-dd`. */
export function lastMonths(today: string, count: number): string[] {
  const base = Number(today.slice(0, 4)) * 12 + Number(today.slice(5, 7)) - 1;
  return Array.from({ length: count }, (_, i) => base - 1 - i).map((n) => `${Math.floor(n / 12)}-${String((n % 12) + 1).padStart(2, '0')}`);
}
