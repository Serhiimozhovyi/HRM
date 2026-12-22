import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Params, Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { CompensationService, PayrollControlDto, PayrollMonthsDto, PayrollPathDto, PayrollRowDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { CONTROL_STYLES, num, quiet } from '../hr-control/control-common';
import { driverLines, monthLabel, qty, signedPercent, signedUah, uah } from './payroll-common';
import { PayrollReportPanel } from './payroll-report';

type State = 'loading' | 'ready' | 'error' | 'forbidden' | 'notFound' | 'off' | 'empty';

/**
 * «Контроль ФОП» (БВ-9): бюджет проти нарахувань, чинники відхилення й місячний звіт C&B. Обраний місяць, вузол і розріз — в адресі, тож «назад» і
 * посилання з алерту працюють. Малі групи ховає сервер: екран лише пояснює, чому чисел немає, і не рахує їх відніманням.
 */
@Component({
  selector: 'app-payroll-control',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiEmptyState, UiStatusBadge, PayrollReportPanel],
  template: `
    <ui-page-header [title]="'payroll.title' | transloco" [subtitle]="'payroll.subtitle' | transloco">
      @if (can(perms.payrollImport)) { <a uiButton routerLink="/payroll/import" data-test="payroll-import-link">{{ 'payroll.importLink' | transloco }}</a> }
    </ui-page-header>

    @if (months(); as m) {
      @if (m.months.length) {
        <div class="filters">
          <ui-form-field #mf [label]="'payroll.month' | transloco">
            <select [id]="mf.controlId" (change)="go({ month: $any($event.target).value })" data-test="payroll-month">
              @for (x of m.months; track x.month) { <option [value]="x.month" [selected]="x.month === month()">{{ monthLabel(x.month) }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #ef [label]="'payroll.enterprise' | transloco">
            <select [id]="ef.controlId" (change)="open('enterprise', $any($event.target).value)" data-test="payroll-enterprise">
              <option value="" [selected]="!enterpriseId()">{{ (m.wholeCompany ? 'payroll.wholeCompany' : 'payroll.myEnterprises') | transloco }}</option>
              @for (e of m.enterprises; track e.id) { <option [value]="e.id" [selected]="e.id === enterpriseId()">{{ e.name }}</option> }
            </select>
          </ui-form-field>
          @if (data()?.testData) { <ui-status-badge tone="warn" data-test="payroll-test-data">{{ 'payroll.testData' | transloco }}</ui-status-badge> }
        </div>
      }
    }

    @switch (state()) {
      @case ('loading') { <div class="skel" aria-hidden="true" data-test="payroll-loading"><span></span><span></span><span></span></div> }
      @case ('empty') { <ui-empty-state icon="chart" [title]="'payroll.empty' | transloco" [description]="'payroll.emptyHint' | transloco" data-test="payroll-empty" /> }
      @case ('off') { <p class="mute" data-test="payroll-off">{{ 'payroll.off' | transloco }}</p> }
      @case ('forbidden') { <p class="mute" data-test="payroll-forbidden">{{ 'payroll.forbidden' | transloco }}</p> }
      @case ('notFound') {
        <div class="notice" data-test="payroll-not-found">{{ 'payroll.notFound' | transloco }}
          <button uiButton size="sm" type="button" (click)="open('company', null)">{{ 'payroll.toTop' | transloco }}</button></div>
      }
      @case ('error') {
        <div class="notice warn" role="alert" data-test="payroll-error">{{ 'payroll.error' | transloco }}
          <button uiButton size="sm" type="button" (click)="retry()" data-test="payroll-retry">{{ 'home.queue.common.retry' | transloco }}</button></div>
      }
      @default {
        @if (data(); as d) {
          <nav class="path" [attr.aria-label]="'payroll.path' | transloco" data-test="payroll-path">
            @for (p of d.path; track $index; let last = $last) {
              @if (last) { <span aria-current="page">{{ p.label }}</span> } @else { <button type="button" (click)="openPath(p)">{{ p.label }}</button><span aria-hidden="true">›</span> }
            }
          </nav>

          @if (!d.hasBudget || !d.hasAccruals) {
            <p class="notice warn" data-test="payroll-missing">{{ (!d.hasBudget && !d.hasAccruals ? 'payroll.missing.both' : d.hasBudget ? 'payroll.missing.accruals' : 'payroll.missing.budget') | transloco }}</p>
          }

          @if (d.total; as t) {
            @if (t.suppressed) {
              <p class="notice" data-test="payroll-total-hidden">{{ 'payroll.hiddenTotal' | transloco: { n: d.minGroup } }}</p>
            } @else {
              <section class="tiles" [attr.aria-label]="'payroll.totals' | transloco" data-test="payroll-tiles">
                <div class="tile"><span class="l">{{ 'payroll.budget' | transloco }}</span><span class="n">{{ uah(t.budget) }}</span></div>
                <div class="tile"><span class="l">{{ 'payroll.fact' | transloco }}</span><span class="n">{{ uah(t.fact) }}</span>
                  <span class="s">{{ 'payroll.people' | transloco: { n: qty(t.people) } }}</span></div>
                <div class="tile"><span class="l">{{ 'payroll.deviation' | transloco }}</span>
                  <span class="n" [class.over]="num(t.deviation) > 0" data-test="payroll-deviation">{{ signedUah(t.deviation) }}</span>
                  <span class="s">{{ t.deviationPercent === null ? ('payroll.noPercent' | transloco) : ('payroll.ofBudget' | transloco: { p: signedPercent(t.deviationPercent) }) }}</span></div>
                <div class="tile"><span class="l">{{ 'payroll.rates' | transloco }}</span><span class="n">{{ qty(t.factFte) }} / {{ qty(t.plannedRate) }}</span>
                  <span class="s">{{ t.vacantRate === null ? ('payroll.noStaffing' | transloco) : ('payroll.vacant' | transloco: { n: qty(t.vacantRate) }) }}</span></div>
              </section>
            }
          }

          <div class="cols" [class.single]="!d.total || d.total.suppressed">
            <section class="card" [attr.aria-label]="'payroll.table' | transloco">
              @if (canCut()) {
                <div class="tabs" role="tablist">
                  @for (c of ['structure', 'position']; track c) {
                    <button type="button" class="tab" role="tab" [attr.aria-selected]="cut() === c" (click)="go({ cut: c === 'structure' ? null : c })" [attr.data-test]="'payroll-cut-' + c">
                      {{ 'payroll.cuts.' + c | transloco }}</button>
                  }
                </div>
              }
              @if (d.rows.length === 0) { <p class="mute" data-test="payroll-no-rows">{{ 'payroll.noRows' | transloco }}</p> } @else {
                <table data-test="payroll-table">
                  <caption class="ui-sr-only">{{ 'payroll.table' | transloco }}</caption>
                  <thead><tr>
                    <th scope="col">{{ 'payroll.name' | transloco }}</th><th scope="col" class="r">{{ 'payroll.budget' | transloco }}</th>
                    <th scope="col" class="r">{{ 'payroll.fact' | transloco }}</th><th scope="col" class="r">{{ 'payroll.deviation' | transloco }}</th>
                    <th scope="col" class="r">%</th><th scope="col" class="r">{{ 'payroll.ratesShort' | transloco }}</th>
                  </tr></thead>
                  <tbody>
                    @for (r of d.rows; track r.key) {
                      <tr data-test="payroll-row" [class.dim]="r.suppressed">
                        <th scope="row">
                          @if (drillable(r)) { <button type="button" class="link" (click)="openRow(r)">{{ r.label }}</button> } @else { {{ r.label }} }
                        </th>
                        @if (r.suppressed) {
                          <td colspan="5" class="mute">{{ 'payroll.hiddenRow' | transloco }}</td>
                        } @else {
                          <td class="r">{{ uah(r.budget) }}</td><td class="r">{{ uah(r.fact) }}</td>
                          <td class="r" [class.over]="num(r.deviation) > 0">{{ signedUah(r.deviation) }}</td>
                          <td class="r">{{ signedPercent(r.deviationPercent) }}</td><td class="r">{{ qty(r.factFte) }} / {{ qty(r.plannedRate) }}</td>
                        }
                      </tr>
                    }
                  </tbody>
                </table>
                @if (hasHidden()) { <p class="mute small" data-test="payroll-hidden-note">{{ 'payroll.hiddenNote' | transloco: { n: d.minGroup } }}</p> }
              }
            </section>

            @if (d.total && !d.total.suppressed) {
              <section class="card" data-test="payroll-drivers">
                <h2>{{ 'payroll.driversTitle' | transloco }}</h2>
                <p class="legend small"><span><i class="sw over-bg"></i>{{ 'payroll.legendOver' | transloco }}</span><span><i class="sw under-bg"></i>{{ 'payroll.legendUnder' | transloco }}</span></p>
                @if (drivers().length === 0) { <p class="mute">{{ 'payroll.noDrivers' | transloco }}</p> }
                <ul class="drivers">
                  @for (x of drivers(); track x.code) {
                    <li data-test="payroll-driver" [attr.title]="('payroll.driverHint.' + x.code) | transloco">
                      <div class="line"><span>{{ 'payroll.driver.' + x.code | transloco }}</span><strong>{{ signedUah(x.amount) }}</strong></div>
                      <div class="track" aria-hidden="true"><span [class]="x.amount > 0 ? 'over-bg' : 'under-bg'" [style.width.%]="x.width"></span></div>
                      @if (x.top.length) { <div class="mute small">@for (r of x.top; track r.label; let last = $last) { {{ r.label }} {{ signedUah(r.amount) }}{{ last ? '' : ' · ' }} }</div> }
                    </li>
                  }
                </ul>
                @if (hiddenDrivers()) { <p class="mute small" data-test="payroll-hidden-drivers">{{ 'payroll.hiddenDrivers' | transloco }}</p> }
                <h2>{{ 'payroll.signals' | transloco }}</h2>
                <dl data-test="payroll-signals">
                  <dt>{{ 'payroll.raises' | transloco }}</dt><dd>{{ signal(d.total.raises) }}@if (num(d.total.raises) > 0) { · {{ signedUah(d.total.raisesAmount) }}}</dd>
                  <dt>{{ 'payroll.rateChanges' | transloco }}</dt><dd>{{ signal(d.total.rateChanges) }}</dd>
                  <dt>{{ 'payroll.longAbsent' | transloco }}</dt><dd>{{ signal(d.total.longAbsent) }}</dd>
                </dl>
                <p class="mute small">{{ (d.hasPrevious ? 'payroll.signalsNote' : 'payroll.noPrevious') | transloco: { n: d.minGroup } }}</p>
              </section>
            }
          </div>

          @if (enterpriseId(); as e) { @if (!departmentId()) { <app-payroll-report [month]="d.month" [enterpriseId]="e" /> } }
          @else { <p class="mute small" data-test="payroll-report-hint">{{ 'payroll.reportHint' | transloco }}</p> }
        }
      }
    }
  `,
  styles: `${CONTROL_STYLES}
    .filters { align-items: center; }
    .path { display: flex; gap: 6px; align-items: center; flex-wrap: wrap; font-size: 13px; margin-bottom: 12px; color: var(--ui-mute); }
    .path [aria-current] { color: var(--ui-ink); font-weight: 600; }
    .path button, .link { border: 0; background: none; padding: 0; font: inherit; color: var(--ui-acc); cursor: pointer; text-align: left; }
    .path button:hover, .link:hover { text-decoration: underline; }
    .cols { display: grid; grid-template-columns: minmax(0, 1fr) 360px; gap: 16px; align-items: start; margin-bottom: 16px; } .cols.single { grid-template-columns: 1fr; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    thead th { text-align: left; font-weight: 500; color: var(--ui-mute); font-size: 12px; }
    th, td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); } tbody th { font-weight: 500; text-align: left; }
    td.r, thead th.r { text-align: right; font-variant-numeric: tabular-nums; white-space: nowrap; } .dim th { color: var(--ui-mute); font-weight: 400; }
    .over { color: var(--ui-warn); font-weight: 600; } p { margin: 0; } .notice { margin-bottom: 12px; }
    .drivers { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 10px; } .line { display: flex; justify-content: space-between; gap: 12px; }
    .line strong { font-variant-numeric: tabular-nums; font-weight: 600; white-space: nowrap; }
    .track { height: 6px; background: var(--ui-bg-3); border-radius: 3px; margin: 4px 0; } .track span { display: block; height: 100%; min-width: 2px; border-radius: 3px; }
    .over-bg { background: var(--ui-warn); } .under-bg { background: var(--ui-acc); }
    .legend { display: flex; gap: 14px; color: var(--ui-mute); } .legend span { display: inline-flex; align-items: center; gap: 5px; } .sw { width: 10px; height: 10px; border-radius: 3px; }
    .skel { display: flex; flex-direction: column; gap: 10px; } .skel span { height: 64px; background: var(--ui-bg-2); border-radius: var(--ui-r); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PayrollControl implements OnInit {
  private readonly api = inject(CompensationService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly query = toSignal(this.route.queryParamMap, { initialValue: this.route.snapshot.queryParamMap });

  protected readonly perms = PERMISSIONS;
  protected readonly num = num;
  protected readonly uah = uah;
  protected readonly signedUah = signedUah;
  protected readonly signedPercent = signedPercent;
  protected readonly qty = qty;
  protected readonly monthLabel = monthLabel;

  protected readonly months = signal<PayrollMonthsDto | null>(null);
  protected readonly data = signal<PayrollControlDto | null>(null);
  protected readonly state = signal<State>('loading');
  private readonly attempt = signal(0);
  private seq = 0;

  /** Місяць з адреси; без нього — найновіший, у якому є і бюджет, і нарахування (бюджет завантажують наперед). */
  protected readonly month = computed(() => {
    const asked = this.query().get('month');
    if (asked) return asked;
    const list = this.months()?.months ?? [];
    return (list.find((m) => m.hasBudget && m.hasAccruals) ?? list[0])?.month ?? null;
  });
  protected readonly departmentId = computed(() => this.query().get('department'));
  /** Підприємство обраного вузла (для підрозділу — зі шляху відповіді). */
  protected readonly enterpriseId = computed(() => this.query().get('enterprise') ?? this.data()?.path.find((p) => p.kind === 'enterprise')?.id
    ?? (this.data()?.total?.kind === 'enterprise' ? this.data()?.total?.id : null) ?? null);
  protected readonly cut = computed(() => (this.canCut() && this.query().get('cut') === 'position' ? 'position' : 'structure'));
  protected readonly canCut = computed(() => this.query().get('enterprise') !== null);
  protected readonly drivers = computed(() => driverLines(this.data()?.total ?? null, this.data()?.rows ?? []));
  protected readonly hiddenDrivers = computed(() => (this.data()?.total?.drivers ?? []).some((d) => d.suppressed));
  protected readonly hasHidden = computed(() => (this.data()?.rows ?? []).some((r) => r.suppressed));

  constructor() {
    effect(() => {
      const month = this.month();
      const q = this.query();
      this.attempt();
      if (this.months() && month) untracked(() => this.load(month, q.get('segment'), q.get('enterprise'), q.get('department')));
    });
  }

  ngOnInit(): void { this.loadMonths(); }

  protected can(permission: string): boolean { return this.auth.hasPermission(permission); }
  protected retry(): void { if (this.months()) this.attempt.update((n) => n + 1); else this.loadMonths(); }

  /** Прихований підрозділ не відкриваємо: усередині приховано все. */
  protected drillable(r: PayrollRowDto): boolean {
    return !r.suppressed && (r.kind === 'segment' || r.kind === 'enterprise' || (r.kind === 'department' && r.hasChildren));
  }

  protected openRow(r: PayrollRowDto): void { this.open(r.kind, r.kind === 'segment' ? r.key.slice('segment:'.length) : r.id); }

  protected openPath(p: PayrollPathDto): void {
    if (p.kind !== 'segment') { this.open(p.kind, p.id); return; }
    const segment = this.months()?.enterprises.find((e) => e.id === this.enterpriseId())?.segment ?? '';
    this.open('segment', segment);
  }

  protected open(kind: string, id: string | null): void {
    this.go({
      segment: kind === 'segment' ? id : null, enterprise: kind === 'enterprise' && id ? id : null, department: kind === 'department' ? id : null, cut: null,
    });
  }

  protected go(queryParams: Params): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams, queryParamsHandling: 'merge' });
  }

  /** Кількість осіб сигналу: 0 — нікого, null — мала група чи немає даних. */
  protected signal(v: number | string | null): string { return v === null ? '—' : qty(v); }

  private loadMonths(): void {
    this.state.set('loading');
    this.api.listPayrollMonths({}, quiet()).subscribe({
      next: (m) => { this.months.set(m); if (m.months.length === 0) this.state.set('empty'); },
      error: (e: unknown) => this.fail(e, 'off'),
    });
  }

  private load(month: string, segment: string | null, enterpriseId: string | null, departmentId: string | null): void {
    const at = ++this.seq;
    if (this.months()?.months.length === 0) return;
    this.state.set('loading');
    const node = departmentId ? { departmentId } : enterpriseId ? { enterpriseId } : segment !== null ? { segment } : {};
    this.api.getPayrollControl({ month, cut: this.cut(), ...node }, quiet()).subscribe({
      next: (d) => { if (at === this.seq) { this.data.set(d); this.state.set('ready'); } },
      error: (e: unknown) => { if (at === this.seq) this.fail(e, 'notFound'); },
    });
  }

  /** Відмова: числа попереднього вузла не лишаються на екрані. */
  private fail(e: unknown, on404: State): void {
    this.data.set(null);
    const status = e instanceof HttpErrorResponse ? e.status : 0;
    this.state.set(status === 403 ? 'forbidden' : status === 404 ? on404 : 'error');
  }
}
