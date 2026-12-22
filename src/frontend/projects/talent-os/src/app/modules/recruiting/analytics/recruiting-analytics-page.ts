import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingAnalyticsDto, RecruitingService } from 'api';
import { UiButton, UiDateInput, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiTabs } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { CsvCell, saveFile, toCsv } from '../../../core/csv';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { num } from '../../manager/manager-common';
import { addDays, kyivDay } from '../interviews/interview-time';
import { OffersReport } from './offers-report';

const PRESETS = [30, 90, 365] as const;
const DATE = /^\d{4}-\d{2}-\d{2}$/;
type Num = number | string | null | undefined;

/** «Аналітика підбору» (БВ-19) і звіт керівнику (БВ-20): воронка, джерела, рекрутери, вакансії за період. Стан — в адресі. */
@Component({
  selector: 'app-recruiting-analytics-page',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiDateInput, UiEmptyState, UiFormField, UiStatusBadge, UiTabs, OffersReport],
  template: `
    <ui-page-header [title]="'recAnalytics.title' | transloco" [subtitle]="'recAnalytics.subtitle' | transloco">
      @if (tab() === 'overview') { <button uiButton type="button" [disabled]="!data()" (click)="download()" data-test="csv">{{ 'recAnalytics.csv' | transloco }}</button> }
    </ui-page-header>
    @if (canOffers) {
      <ui-tabs class="tabs" idPrefix="ra" [tabs]="tabs" [selected]="tab()" [label]="'recAnalytics.title' | transloco" (selectedChange)="state.set({ tab: $event === 'overview' ? '' : $event })" />
    }
    <div class="filters">
      <div class="ui-seg" role="group" [attr.aria-label]="'recAnalytics.period' | transloco">
        @for (p of presets; track p) {
          <button type="button" [attr.aria-pressed]="preset() === p" (click)="setPreset(p)" [attr.data-test]="'preset-' + p">{{ 'recAnalytics.preset.' + p | transloco }}</button>
        }
      </div>
      <ui-form-field #f1 [label]="'recAnalytics.from' | transloco"><ui-date-input [inputId]="f1.controlId" [value]="from()" [max]="to()" (valueChange)="setDate('from', $event)" /></ui-form-field>
      <ui-form-field #f2 [label]="'recAnalytics.to' | transloco"><ui-date-input [inputId]="f2.controlId" [value]="to()" [min]="from()" [max]="today" (valueChange)="setDate('to', $event)" /></ui-form-field>
      @for (s of selects(); track s.key) {
        <ui-form-field #sf [label]="'recAnalytics.' + s.key | transloco">
          <select [id]="sf.controlId" (change)="setFilter(s.key, $any($event.target).value)" [attr.data-test]="'filter-' + s.key">
            <option value="">{{ 'recAnalytics.any' | transloco }}</option>
            @for (o of s.options; track o.id) { <option [value]="o.id" [selected]="o.id === state.v(s.key)">{{ o.name }}</option> }
          </select>
        </ui-form-field>
      }
    </div>

    <div [attr.role]="canOffers ? 'tabpanel' : null" [id]="'ra-panel-' + tab()" [attr.aria-labelledby]="canOffers ? 'ra-tab-' + tab() : null">
    @if (tab() === 'offers') {
      <app-offers-report [from]="from()" [to]="to()" [departmentId]="state.v('departmentId')" />
    } @else {
    @if (error(); as e) { <div class="card" role="alert" data-test="error"><p>{{ e }}</p><button uiButton size="sm" type="button" (click)="load()">{{ 'home.queue.common.retry' | transloco }}</button></div> }
    @if (data(); as d) {
      <div [class.stale]="loading()">
        <div class="tiles" data-test="tiles">
          @for (t of tiles(); track t.key) {
            <div class="tile"><span>{{ 'recAnalytics.tiles.' + t.key | transloco }}</span><strong [class.bad]="t.bad">{{ t.value }}</strong>@if (t.sub) { <span class="sub">{{ t.sub }}</span> }</div>
          }
        </div>

        @if (n(d.summary.applications) === 0 && n(d.summary.activeNow) === 0 && d.vacancies.length === 0) {
          <ui-empty-state [title]="'recAnalytics.empty' | transloco" [description]="'recAnalytics.emptyText' | transloco" />
        } @else {
          <section class="card"><h2>{{ 'recAnalytics.funnel' | transloco }}</h2>
            <p class="hint">{{ 'recAnalytics.funnelHint' | transloco }}</p>
            <div class="scroll"><table class="t" data-test="funnel">
              <thead><tr><th scope="col">{{ 'recAnalytics.stage' | transloco }}</th><th scope="col" class="bar">{{ 'recAnalytics.reached' | transloco }}</th><th scope="col" class="num"></th>
                @for (c of ['fromPrevious', 'fromFirst', 'avgDays', 'overdueShare', 'now']; track c) { <th scope="col" class="num">{{ 'recAnalytics.' + c | transloco }}</th> }</tr></thead>
              <tbody>@for (s of d.stages; track s.code) {
                <tr><th scope="row">{{ s.name }}</th><td class="bar"><i [style.width.%]="width(s.reached)"></i></td><td class="num"><strong>{{ s.reached }}</strong></td>
                  <td class="num">{{ pct(s.fromPrevious) }}</td><td class="num">{{ pct(s.fromFirst) }}</td>
                  <td class="num">{{ dec(s.avgDays) }}@if (s.slaDays && s.avgDays !== null) { <span class="ui-mute">{{ 'recAnalytics.ofSla' | transloco: { n: s.slaDays } }}</span> }</td>
                  <td class="num">{{ pct(s.overdueShare) }}</td><td class="num">{{ s.code === 'hired' ? '–' : s.now }}</td></tr>
              }</tbody></table></div>
          </section>

          <section class="card"><h2>{{ 'recAnalytics.sources' | transloco }}</h2>
            @if (d.sources.length) {
              <div class="scroll"><table class="t" data-test="sources">
                <thead><tr><th scope="col">{{ 'recAnalytics.source' | transloco }}</th>@for (c of ['applications', 'relevant', 'relevantShare', 'hired', 'hiredShare']; track c) { <th scope="col" class="num">{{ 'recAnalytics.' + c | transloco }}</th> }</tr></thead>
                <tbody>@for (s of d.sources; track s.code) {
                  <tr><th scope="row">{{ s.name }}</th><td class="num">{{ s.applications }}</td><td class="num">{{ s.relevant }}</td><td class="num">{{ pct(s.relevantShare) }}</td><td class="num">{{ s.hired }}</td><td class="num">{{ pct(s.hiredShare) }}</td></tr>
                }</tbody></table></div>
            } @else { <p class="ui-mute">{{ 'recAnalytics.noNew' | transloco }}</p> }
          </section>

          <section class="card"><h2>{{ 'recAnalytics.recruiters' | transloco }}</h2>
            @if (d.recruiters.length) {
              <div class="scroll"><table class="t" data-test="recruiters">
                <thead><tr><th scope="col">{{ 'recAnalytics.recruiterId' | transloco }}</th>@for (c of recruiterCols; track c) { <th scope="col" class="num">{{ 'recAnalytics.' + c | transloco }}</th> }</tr></thead>
                <tbody>@for (r of d.recruiters; track r.userId) {
                  <tr><th scope="row">{{ r.name }}</th>@for (c of recruiterCols; track c) { <td class="num" [class.bad]="c === 'overdueNow' && n(r[c]) > 0">{{ r[c] }}</td> }</tr>
                }</tbody></table></div>
            } @else { <p class="ui-mute">{{ 'recAnalytics.noRecruiters' | transloco }}</p> }
          </section>

          <section class="card"><h2>{{ 'recAnalytics.vacancies' | transloco }}</h2>
            @if (d.vacancies.length) {
              <div class="scroll"><table class="t" data-test="vacancies">
                <thead><tr><th scope="col">{{ 'recAnalytics.vacancyId' | transloco }}</th><th scope="col">{{ 'recAnalytics.status' | transloco }}</th>
                  @for (c of vacancyCols; track c) { <th scope="col" class="num">{{ 'recAnalytics.' + c | transloco }}</th> }<th scope="col" class="num">{{ 'recAnalytics.filled' | transloco }}</th></tr></thead>
                <tbody>@for (v of d.vacancies; track v.id) {
                  <tr><th scope="row"><a [routerLink]="['/recruiting/vacancies', v.id]">{{ v.title }}</a><span class="ui-mute block">{{ v.departmentName }}</span></th>
                    <td><ui-status-badge [tone]="v.status === 'open' ? 'accent' : 'neutral'">{{ (v.status === 'open' ? 'recAnalytics.open' : 'recAnalytics.closed') | transloco }}</ui-status-badge></td>
                    @for (c of vacancyCols; track c) { <td class="num" [class.bad]="(c === 'overdueNow' || c === 'awaitingDecision') && n(v[c]) > 0">{{ v[c] }}</td> }
                    <td class="num">{{ v.hired }} / {{ v.openings }}</td></tr>
                }</tbody></table></div>
            } @else { <p class="ui-mute">{{ 'recAnalytics.noVacancies' | transloco }}</p> }
          </section>
          <details><summary>{{ 'recAnalytics.how' | transloco }}</summary><p>{{ 'recAnalytics.howText' | transloco }}</p></details>
        }
      </div>
    } @else if (loading()) { <p class="ui-mute">{{ 'app.loading' | transloco }}</p> }
    }
    </div>
  `,
  styles: `
    .tabs { display: block; margin-bottom: 16px; }
    .filters { display: flex; gap: 12px; align-items: flex-end; flex-wrap: wrap; margin-bottom: 16px; }
    .filters ui-form-field { min-width: 140px; max-width: 240px; }
    .stale { opacity: 0.6; }
    .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(160px, 1fr)); gap: 10px; margin-bottom: 16px; }
    .tile { display: flex; flex-direction: column; gap: 2px; padding: 12px 14px; font-size: 13px; border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); }
    .tile strong { font-size: 22px; font-weight: 600; line-height: 1.2; }
    .sub, .hint { font-size: 12px; color: var(--ui-mute); }
    .hint { margin: 0 0 8px; }
    .card { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; margin-bottom: 16px; font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; margin: 0 0 8px; }
    .scroll { overflow-x: auto; }
    .t { width: 100%; border-collapse: collapse; }
    .t th, .t td { text-align: left; padding: 6px 8px; border-top: 1px solid var(--ui-line); font-weight: 400; }
    .t thead th { border-top: 0; color: var(--ui-mute); font-weight: 500; vertical-align: bottom; }
    .t .num { text-align: right; font-variant-numeric: tabular-nums; }
    .bar { width: 28%; }
    .bar i { display: block; height: 12px; background: var(--ui-acc); border-radius: 0 4px 4px 0; }
    .bad { color: var(--ui-bad); }
    .block { display: block; font-size: 12px; }
    details { font-size: 13px; } summary { cursor: pointer; font-weight: 500; } details p { max-width: 90ch; color: var(--ui-ink-2); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RecruitingAnalyticsPage implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly i18n = inject(TranslocoService);
  protected readonly state = listState('recruiting-analytics');

  protected readonly today = kyivDay(new Date());
  protected readonly presets = PRESETS;
  protected readonly recruiterCols = ['applications', 'moves', 'interviews', 'hired', 'activeNow', 'overdueNow'] as const;
  protected readonly vacancyCols = ['ageDays', 'applications', 'activeNow', 'overdueNow', 'approved', 'declined', 'awaitingDecision'] as const;

  /** «Офери» (Q-342) — з правом на офер; стан вкладки — в адресі. */
  protected readonly canOffers = inject(AuthService).hasPermission(PERMISSIONS.offerRead);
  protected readonly tabs = (['overview', 'offers'] as const).map((key) => ({ key, label: this.i18n.translate(`recAnalytics.tabs.${key}`) }));
  protected readonly tab = computed(() => (this.canOffers && this.state.v('tab') === 'offers' ? 'offers' : 'overview'));

  protected readonly to = computed(() => (DATE.test(this.state.v('to')) ? this.state.v('to') : this.today));
  protected readonly from = computed(() => (DATE.test(this.state.v('from')) ? this.state.v('from') : addDays(this.to(), -89)));
  protected readonly preset = computed(() => PRESETS.find((p) => this.to() === this.today && this.from() === addDays(this.today, 1 - p)) ?? null);

  protected readonly data = signal<RecruitingAnalyticsDto | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal<string | null>(null);
  private request = 0;

  protected readonly selects = computed(() => {
    const d = this.data();
    return [
      { key: 'departmentId', options: d?.departments ?? [] },
      { key: 'vacancyId', options: d?.vacancyOptions ?? [] },
      { key: 'recruiterId', options: d?.recruiterOptions ?? [] },
    ].filter((s) => (this.tab() === 'overview' || s.key === 'departmentId') && (s.options.length > 1 || this.state.v(s.key)));
  });
  protected readonly tiles = computed(() => {
    const s = this.data()?.summary;
    if (!s) return [];
    const share = (part: Num, whole: Num) => (num(whole) > 0 ? this.i18n.translate('recAnalytics.share', { n: this.pct((100 * num(part)) / num(whole)) }) : '');
    const days = (v: Num) => (v == null ? '–' : this.i18n.translate('recAnalytics.days', { n: this.dec(v) }));
    return [
      { key: 'candidates', value: String(s.candidates), sub: '', bad: false },
      { key: 'relevant', value: String(s.relevant), sub: share(s.relevant, s.applications), bad: false },
      { key: 'hired', value: String(s.hired), sub: '', bad: false },
      { key: 'avgDaysToHire', value: days(s.avgDaysToHire), sub: '', bad: false },
      { key: 'activeNow', value: String(s.activeNow), sub: '', bad: false },
      { key: 'overdueNow', value: String(s.overdueNow), sub: share(s.overdueNow, s.activeNow), bad: num(s.overdueNow) > 0 },
      { key: 'vacanciesOpen', value: String(s.vacanciesOpen), sub: '', bad: false },
      { key: 'vacanciesClosed', value: String(s.vacanciesClosed), sub: s.avgDaysToClose == null ? '' : this.i18n.translate('recAnalytics.closeAvg', { n: this.dec(s.avgDaysToClose) }), bad: false },
    ];
  });
  private readonly widest = computed(() => Math.max(1, ...(this.data()?.stages ?? []).map((s) => num(s.reached))));

  protected readonly n = (v: Num): number => num(v ?? 0);
  protected readonly dec = (v: Num): string => (v == null ? '–' : num(v).toLocaleString('uk-UA', { maximumFractionDigits: 1 }));
  protected readonly pct = (v: Num): string => (v == null ? '–' : `${this.dec(v)} %`);
  protected width(reached: Num): number { return (100 * num(reached ?? 0)) / this.widest(); }

  ngOnInit(): void { this.load(); }

  protected setPreset(days: number): void {
    void this.state.set({ to: '', from: days === 90 ? '' : addDays(this.today, 1 - days) });
    this.load();
  }
  protected setDate(key: 'from' | 'to', value: string | null): void {
    // Не даємо «дню» зсунути початок: коли міняють лише кінець, початок лишається тим, що на екрані.
    void this.state.set({ from: this.from(), to: this.to(), [key]: value ?? '' });
    this.load();
  }
  protected setFilter(key: string, value: string): void {
    void this.state.set({ [key]: value });
    this.load();
  }

  protected load(): void {
    const request = ++this.request;
    this.loading.set(true);
    this.error.set(null);
    this.api.getRecruitingAnalytics({
      from: this.from(), to: this.to(), departmentId: this.state.v('departmentId') || undefined,
      vacancyId: this.state.v('vacancyId') || undefined, recruiterId: this.state.v('recruiterId') || undefined,
    }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (d) => {
        if (request !== this.request) return;
        this.data.set(d);
        this.loading.set(false);
      },
      error: (e: HttpErrorResponse) => {
        if (request !== this.request) return;
        this.data.set(null);
        this.loading.set(false);
        this.error.set((e.status === 422 ? (e.error as { title?: string } | null)?.title : null) ?? this.i18n.translate('recAnalytics.error'));
      },
    });
  }

  protected download(): void {
    const d = this.data();
    if (!d) return;
    const t = (k: string) => this.i18n.translate(`recAnalytics.${k}`);
    const v = (x: Num): CsvCell => (x == null ? null : num(x));
    saveFile(toCsv([
      [t('title'), d.from, d.to], [],
      ...this.tiles().map((x) => [t(`tiles.${x.key}`), v(d.summary[x.key as keyof typeof d.summary])]), [],
      ['stage', 'reached', 'fromPrevious', 'fromFirst', 'avgDays', 'overdueShare', 'now'].map(t),
      ...d.stages.map((s) => [s.name, v(s.reached), v(s.fromPrevious), v(s.fromFirst), v(s.avgDays), v(s.overdueShare), v(s.now)]), [],
      ['source', 'applications', 'relevant', 'relevantShare', 'hired', 'hiredShare'].map(t),
      ...d.sources.map((s) => [s.name, v(s.applications), v(s.relevant), v(s.relevantShare), v(s.hired), v(s.hiredShare)]), [],
      ['recruiterId', ...this.recruiterCols].map(t),
      ...d.recruiters.map((r) => [r.name, ...this.recruiterCols.map((c) => v(r[c]))]), [],
      ['vacancyId', 'departmentId', 'status', ...this.vacancyCols, 'hired', 'openings'].map(t),
      ...d.vacancies.map((x) => [x.title, x.departmentName, t(x.status === 'open' ? 'open' : 'closed'), ...this.vacancyCols.map((c) => v(x[c])), v(x.hired), v(x.openings)]),
    ]), `recruiting-${d.from}-${d.to}.csv`, 'text/csv;charset=utf-8');
  }
}
