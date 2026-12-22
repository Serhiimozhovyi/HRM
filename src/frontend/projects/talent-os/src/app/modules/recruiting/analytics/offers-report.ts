import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OffersReportDto, OffersReportRowDto, RecruitingService } from 'api';
import { UiButton, UiEmptyState } from 'ui';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { num } from '../../manager/manager-common';

type Num = number | string | null | undefined;

/**
 * «Офери» (Q-342): скільки прийнято, чому відмовляються, скільки чекаємо на відповідь — разом і за підрозділами. Сум немає. Частки, час і
 * причини малих груп сховано (той самий поріг, що й в аналітиці звільнень).
 */
@Component({
  selector: 'app-offers-report',
  imports: [TranslocoPipe, UiButton, UiEmptyState],
  template: `
    @if (failed(); as f) {
      @if (f === 'off') { <ui-empty-state [title]="'recAnalytics.offers.off' | transloco" [description]="'recAnalytics.offers.offText' | transloco" data-test="offers-off" /> }
      @else { <div class="card" role="alert" data-test="offers-error"><p>{{ f }}</p><button uiButton size="sm" type="button" (click)="load()">{{ 'home.queue.common.retry' | transloco }}</button></div> }
    }
    @if (data(); as d) {
      <div [class.stale]="loading()">
        @if (n(d.total.submitted) === 0) {
          <ui-empty-state [title]="'recAnalytics.offers.empty' | transloco" [description]="'recAnalytics.emptyText' | transloco" />
        } @else {
          <div class="tiles" data-test="offers-tiles">
            @for (t of tiles(); track t.key) { <div class="tile"><span>{{ 'recAnalytics.offers.' + t.key | transloco }}</span><strong>{{ t.value }}</strong></div> }
          </div>
          <section class="card"><h2>{{ 'recAnalytics.offers.reasonsTitle' | transloco }}</h2>
            @if (d.reasonsHidden) { <p class="ui-mute" data-test="offers-reasons-hidden">{{ 'recAnalytics.offers.reasonsHidden' | transloco: { n: d.minGroup } }}</p> }
            @else if (d.reasons.length) {
              <div class="scroll"><table class="t" data-test="offers-reasons">
                <thead><tr><th scope="col">{{ 'recAnalytics.offers.reason' | transloco }}</th><th scope="col" class="num">{{ 'recAnalytics.offers.count' | transloco }}</th><th scope="col" class="num">{{ 'recAnalytics.offers.share' | transloco }}</th></tr></thead>
                <tbody>@for (r of d.reasons; track r.kind) {
                  <tr><th scope="row">{{ (r.kind === 'unspecified' ? 'recAnalytics.offers.unspecified' : 'hiring.offer.answer.kinds.' + r.kind) | transloco }}</th><td class="num">{{ r.count }}</td><td class="num">{{ pct(r.share) }}</td></tr>
                }</tbody></table></div>
            } @else { <p class="ui-mute">{{ 'recAnalytics.offers.noDeclines' | transloco }}</p> }
          </section>
          <section class="card"><h2>{{ 'recAnalytics.offers.byDepartment' | transloco }}</h2>
            <div class="scroll"><table class="t" data-test="offers-departments">
              <thead><tr><th scope="col">{{ 'recAnalytics.departmentId' | transloco }}</th>@for (c of cols; track c) { <th scope="col" class="num">{{ 'recAnalytics.offers.' + c | transloco }}</th> }
                <th scope="col" class="num">{{ 'recAnalytics.offers.acceptedShare' | transloco }}</th><th scope="col" class="num">{{ 'recAnalytics.offers.avgDaysToAnswer' | transloco }}</th></tr></thead>
              <tbody>@for (x of d.byDepartment; track x.id) {
                <tr><th scope="row">{{ x.name }}</th>@for (c of cols; track c) { <td class="num">{{ x.row[c] }}</td> }
                  <td class="num">{{ x.row.tooFew ? few() : pct(x.row.acceptedShare) }}</td><td class="num">{{ x.row.tooFew ? few() : dec(x.row.avgDaysToAnswer) }}</td></tr>
              }</tbody></table></div>
          </section>
        }
        <details><summary>{{ 'recAnalytics.how' | transloco }}</summary><p>{{ 'recAnalytics.offers.howText' | transloco: { n: d.minGroup } }}</p></details>
      </div>
    } @else if (loading()) { <p class="ui-mute">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: `
    .stale { opacity: 0.6; }
    .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(160px, 1fr)); gap: 10px; margin-bottom: 16px; }
    .tile { display: flex; flex-direction: column; gap: 2px; padding: 12px 14px; font-size: 13px; border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); }
    .tile strong { font-size: 22px; font-weight: 600; line-height: 1.2; }
    .card { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; margin-bottom: 16px; font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; margin: 0 0 8px; } p { margin: 0; }
    .scroll { overflow-x: auto; }
    .t { width: 100%; border-collapse: collapse; }
    .t th, .t td { text-align: left; padding: 6px 8px; border-top: 1px solid var(--ui-line); font-weight: 400; }
    .t thead th { border-top: 0; color: var(--ui-mute); font-weight: 500; vertical-align: bottom; }
    .t .num { text-align: right; font-variant-numeric: tabular-nums; }
    details { font-size: 13px; } summary { cursor: pointer; font-weight: 500; } details p { max-width: 90ch; color: var(--ui-ink-2); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OffersReport {
  readonly from = input.required<string>();
  readonly to = input.required<string>();
  readonly departmentId = input('');

  private readonly api = inject(RecruitingService);
  private readonly i18n = inject(TranslocoService);
  protected readonly cols = ['submitted', 'accepted', 'declined', 'expired', 'waiting', 'inProgress', 'stopped'] as const;
  protected readonly data = signal<OffersReportDto | null>(null);
  protected readonly loading = signal(false);
  /** `off` — функцію оферів вимкнено; інакше — текст помилки. */
  protected readonly failed = signal<string | null>(null);
  private request = 0;

  protected readonly tiles = computed(() => {
    const t = this.data()?.total;
    if (!t) return [];
    const days = (r: OffersReportRowDto) => (r.avgDaysToAnswer == null ? '–' : this.i18n.translate('recAnalytics.days', { n: this.dec(r.avgDaysToAnswer) }));
    return [
      { key: 'submitted', value: String(t.submitted) }, { key: 'accepted', value: String(t.accepted) }, { key: 'declined', value: String(t.declined) },
      { key: 'waiting', value: String(t.waiting) },
      { key: 'acceptedShare', value: t.tooFew ? this.few() : this.pct(t.acceptedShare) }, { key: 'avgDaysToAnswer', value: t.tooFew ? this.few() : days(t) },
    ];
  });

  constructor() {
    effect(() => { this.from(); this.to(); this.departmentId(); untracked(() => this.load()); });
  }

  protected readonly n = (v: Num): number => num(v ?? 0);
  protected readonly few = (): string => this.i18n.translate('recAnalytics.offers.few');
  protected readonly dec = (v: Num): string => (v == null ? '–' : num(v).toLocaleString('uk-UA', { maximumFractionDigits: 1 }));
  protected readonly pct = (v: Num): string => (v == null ? '–' : `${this.dec(v)} %`);

  protected load(): void {
    const request = ++this.request;
    this.loading.set(true);
    this.failed.set(null);
    this.api.getOffersReport({ from: this.from(), to: this.to(), departmentId: this.departmentId() || undefined }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (d) => { if (request === this.request) { this.data.set(d); this.loading.set(false); } },
      error: (e: HttpErrorResponse) => {
        if (request !== this.request) return;
        this.data.set(null);
        this.loading.set(false);
        this.failed.set(e.status === 404 ? 'off' : (e.status === 422 ? (e.error as { title?: string } | null)?.title : null) ?? this.i18n.translate('recAnalytics.error'));
      },
    });
  }
}
