import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DepartmentDto, ExitAnalyticsCell, ExitAnalyticsDto, OffboardingService, OrgService } from 'api';
import { UiEmptyState, UiFormField, UiPageHeader, UiDateInput } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ONBOARDING_STYLES, kyivToday, num } from '../common';
import { OffboardingFeatures } from './offboarding-features';

const PERIODS = ['month', 'quarter', 'year'] as const;

/**
 * «Аналітика звільнень»: лише агрегати завершених справ (звільнено й закрито) за календарним періодом. Малі групи приховано: «< N».
 * Вільний текст і індивідуальні відповіді тут не показуються.
 */
@Component({
  selector: 'app-exit-analytics',
  imports: [UiDateInput, TranslocoPipe, KyivDatePipe, UiPageHeader, UiFormField, UiEmptyState],
  template: `
    <ui-page-header [title]="'offboarding.analytics.title' | transloco" [subtitle]="'offboarding.analytics.subtitle' | transloco" [crumbs]="'offboarding.list.title' | transloco" />
    @if (off()) {
      <ui-empty-state icon="info" [title]="'offboarding.off.title' | transloco" [description]="'offboarding.analytics.off' | transloco" data-test="analytics-off" />
    } @else {
      <div class="filters">
        <ui-form-field #pr [label]="'offboarding.analytics.period' | transloco">
          <select [id]="pr.controlId" (change)="setPeriod($any($event.target).value)" data-test="analytics-period">
            @for (p of periods; track p) { <option [value]="p" [selected]="p === period()">{{ 'offboarding.analytics.periods.' + p | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #fr [label]="'offboarding.analytics.from' | transloco" [hint]="'offboarding.analytics.fromHint' | transloco">
          <ui-date-input [inputId]="fr.controlId" [value]="from()" (valueChange)="setFrom($event)" data-test="analytics-from" />
        </ui-form-field>
        @if (departments().length) {
          <ui-form-field #dp [label]="'onboarding.list.department' | transloco">
            <select [id]="dp.controlId" (change)="setDepartment($any($event.target).value)" data-test="analytics-department">
              <option value="">{{ 'offboarding.analytics.allDepartments' | transloco }}</option>
              @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="d.id === departmentId()">{{ d.name }}</option> }
            </select>
          </ui-form-field>
        }
      </div>

      @if (denied()) {
        <ui-empty-state icon="info" [title]="'offboarding.analytics.denied' | transloco" data-test="analytics-denied" />
      }
      @if (data(); as d) {
        <p class="range" data-test="analytics-range">{{ 'offboarding.analytics.range' | transloco }}: <span class="ui-mono">{{ d.from | kyivDate }} – {{ last(d.to) | kyivDate }}</span></p>
        @if (d.suppressed) {
          <p class="notice warn" data-test="analytics-suppressed">{{ 'offboarding.analytics.suppressed' | transloco: { min: min(d) } }}</p>
        } @else if (d.total === null || d.total === undefined) {
          <ui-empty-state icon="info" [title]="'offboarding.analytics.empty' | transloco" [description]="'offboarding.analytics.emptyText' | transloco" data-test="analytics-empty" />
        } @else {
          <div class="tiles">
            <div class="tile" data-test="tile-total"><span class="ui-mute">{{ 'offboarding.analytics.total' | transloco }}</span><strong>{{ d.total }}</strong></div>
            @if (d.interviews) {
              <div class="tile" data-test="tile-interviews"><span class="ui-mute">{{ 'offboarding.analytics.interviews' | transloco }}</span><strong>{{ cell(d.interviews, d) }}</strong></div>
            }
          </div>
          <div class="grid2">
            <section class="card" data-test="by-category">
              <h2>{{ 'offboarding.analytics.byCategory' | transloco }}</h2>
              <table class="t">
                <thead><tr><th scope="col">{{ 'offboarding.analytics.category' | transloco }}</th><th scope="col" class="num">{{ 'offboarding.analytics.count' | transloco }}</th></tr></thead>
                <tbody>
                  @for (e of entries(d.byCategory); track e.key) {
                    <tr [attr.data-test]="'cat-' + e.key"><td>{{ 'offboarding.categories.' + e.key | transloco }}</td>
                      <td class="num ui-mono" [class.hidden-cell]="e.cell.suppressed">{{ cell(e.cell, d) }}</td></tr>
                  } @empty { <tr><td colspan="2" class="ui-mute">—</td></tr> }
                </tbody>
              </table>
            </section>
            @if (d.byReason) {
              <section class="card" data-test="by-reason">
                <h2>{{ 'offboarding.analytics.byReason' | transloco }}</h2>
                <table class="t">
                  <thead><tr><th scope="col">{{ 'offboarding.analytics.reason' | transloco }}</th><th scope="col" class="num">{{ 'offboarding.analytics.count' | transloco }}</th></tr></thead>
                  <tbody>
                    @for (e of entries(d.byReason); track e.key) {
                      <tr [attr.data-test]="'reason-' + e.key"><td>{{ reasonTitle(e.key) }}</td>
                        <td class="num ui-mono" [class.hidden-cell]="e.cell.suppressed">{{ cell(e.cell, d) }}</td></tr>
                    } @empty { <tr><td colspan="2" class="ui-mute">—</td></tr> }
                  </tbody>
                </table>
              </section>
            }
          </div>
          @if (d.scores) {
            <section class="card scores" data-test="scores">
              <h2>{{ 'offboarding.analytics.scores' | transloco }}</h2>
              <table class="t">
                <thead><tr><th scope="col">{{ 'offboarding.analytics.question' | transloco }}</th><th scope="col" class="num">{{ 'offboarding.analytics.average' | transloco }}</th></tr></thead>
                <tbody>
                  @for (s of d.scores; track s.key) {
                    <tr [attr.data-test]="'score-' + s.key"><td>{{ s.text }}</td>
                      <td class="num ui-mono" [class.hidden-cell]="s.suppressed">{{ s.suppressed ? ('offboarding.analytics.hidden' | transloco: { min: min(d) }) : s.average }}</td></tr>
                  }
                </tbody>
              </table>
            </section>
          } @else if (d.interviews?.suppressed) {
            <p class="notice" data-test="interviews-suppressed">{{ 'offboarding.analytics.interviewsHidden' | transloco: { min: min(d) } }}</p>
          }
        }
        <p class="ui-mute small">{{ 'offboarding.analytics.note' | transloco: { min: min(d) } }}</p>
      }
    }
  `,
  styles: `${ONBOARDING_STYLES}
    .range { margin: 0 0 12px; font-size: 13px; }
    .notice { margin: 0 0 12px; }
    .tiles { display: flex; gap: 12px; margin-bottom: 16px; }
    .tile { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); background: var(--ui-bg); padding: 12px 16px; display: flex; flex-direction: column; gap: 4px; min-width: 160px; font-size: 13px; }
    .tile strong { font-size: 22px; font-weight: 600; }
    .t { width: 100%; border-collapse: collapse; font-size: 13px; }
    .t th, .t td { text-align: left; padding: 6px 8px; border-top: 1px solid var(--ui-line); }
    .t thead th { border-top: 0; color: var(--ui-mute); font-weight: 500; }
    .t .num { text-align: right; }
    .hidden-cell { color: var(--ui-mute); }
    .scores { margin-top: 16px; }
    .small { font-size: 12px; margin-top: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitAnalytics implements OnInit {
  private readonly api = inject(OffboardingService);
  private readonly org = inject(OrgService);
  private readonly auth = inject(AuthService);
  private readonly features = inject(OffboardingFeatures);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  protected readonly periods = PERIODS;
  protected readonly period = signal<string>('quarter');
  protected readonly from = signal(kyivToday());
  protected readonly departmentId = signal('');
  protected readonly departments = signal<DepartmentDto[]>([]);
  protected readonly data = signal<ExitAnalyticsDto | null>(null);
  protected readonly off = signal(false);

  ngOnInit(): void {
    // Перехід із віджета HRBP: підрозділ і період з адреси (F-102/2); чужий підрозділ сервер відхиляє 404 — даних не показуємо.
    const q = this.route.snapshot.queryParamMap;
    const period = q.get('period');
    if (period && (PERIODS as readonly string[]).includes(period)) this.period.set(period);
    const from = q.get('from');
    if (from && /^\d{4}-\d{2}-\d{2}$/.test(from)) this.from.set(from);
    this.departmentId.set(q.get('departmentId') ?? '');
    void this.features.load();
    if (this.auth.hasPermission(PERMISSIONS.orgRead)) this.org.listDepartments().subscribe((d) => this.departments.set(d));
    this.load();
  }

  protected setPeriod(v: string): void { this.period.set(v); this.changed(); }
  protected setFrom(v: string): void { this.from.set(v || kyivToday()); this.changed(); }
  protected setDepartment(v: string): void { this.departmentId.set(v); this.changed(); }

  private changed(): void {
    void this.router.navigate([], { relativeTo: this.route, replaceUrl: true, queryParamsHandling: 'merge',
      queryParams: { period: this.period(), from: this.from(), departmentId: this.departmentId() || null } });
    this.load();
  }

  private seq = 0;
  private load(): void {
    const mine = ++this.seq;
    // Нове читання: попередні числа (іншого підрозділу) прибираємо одразу.
    this.data.set(null);
    this.denied.set(false);
    this.api.getExitAnalytics({ period: this.period(), from: this.from(), departmentId: this.departmentId() || undefined }).subscribe({
      next: (d) => { if (mine === this.seq) { this.data.set(d); this.off.set(false); } },
      error: (e: unknown) => {
        if (mine !== this.seq || !(e instanceof HttpErrorResponse)) return;
        // 404 з підрозділом — підрозділ поза областю; без підрозділу — розділ вимкнено.
        if (e.status === 404 && this.departmentId()) this.denied.set(true);
        else if (e.status === 404) this.off.set(true);
        else if (e.status === 403) this.denied.set(true);
      },
    });
  }

  /** Підрозділ поза областю або немає доступу: жодних чисел. */
  protected readonly denied = signal(false);

  protected min(d: ExitAnalyticsDto): number { return num(d.minGroup); }

  /** `to` з API — виключна межа періоду; показуємо останній день. */
  protected last(to: string): string {
    const d = new Date(`${to}T00:00:00Z`);
    d.setUTCDate(d.getUTCDate() - 1);
    return d.toISOString().slice(0, 10);
  }

  protected entries(m: Record<string, ExitAnalyticsCell> | null): { key: string; cell: ExitAnalyticsCell }[] {
    return Object.entries(m ?? {}).map(([key, cell]) => ({ key, cell })).sort((a, b) => num(b.cell.value) - num(a.cell.value));
  }

  protected cell(c: ExitAnalyticsCell, d: ExitAnalyticsDto): string { return c.suppressed || c.value == null ? `< ${this.min(d)}` : String(c.value); }

  protected reasonTitle(code: string): string { return this.features.reference()?.reasons.find((r) => r.code === code)?.title ?? code; }
}
