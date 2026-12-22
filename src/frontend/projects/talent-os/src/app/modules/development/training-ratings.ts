import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningRatedEventDto, LearningRatingsDto } from 'api';
import { UiButton, UiDrawer, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { listState } from '../../core/list-state';
import { DevelopmentNav } from './development-nav';
import { EventRating } from './event-rating';
import { kyivDay } from './kyiv-time';

/** «Оцінки навчання» (`/development/ratings`, `development.events.manage`; БВ-3): за рік, за видами й заходами. Авторів немає ніде, замалу кількість сказано словами. */
@Component({
  selector: 'app-training-ratings',
  imports: [DevelopmentNav, EventRating, TranslocoPipe, KyivDatePipe, UiButton, UiDrawer, UiEmptyState, UiFormField, UiPageHeader],
  template: `
    <ui-page-header [title]="'development.rating.pageTitle' | transloco" [subtitle]="'development.rating.pageSubtitle' | transloco" />
    <app-development-nav />
    @if (off()) {
      <ui-empty-state icon="graduation" [title]="'development.rating.off' | transloco" data-test="rt-off" />
    } @else {
      <div class="bar">
        <ui-form-field [label]="'development.need.year' | transloco" #fy>
          <select [id]="fy.controlId" (change)="setYear($any($event.target).value)" data-test="rt-year">@for (y of years; track y) { <option [value]="y" [selected]="y === year()">{{ y }}</option> }</select>
        </ui-form-field>
      </div>
      @if (failed()) {
        <ui-empty-state icon="alert" [title]="'development.fact.failedTitle' | transloco" [description]="'development.fact.failedText' | transloco" data-test="rt-failed">
          <button uiButton type="button" (click)="load()">{{ 'manager.failed.retry' | transloco }}</button>
        </ui-empty-state>
      } @else if (data(); as d) {
        <p class="muted">{{ 'development.rating.rule' | transloco: { min: d.minCount } }}</p>
        @for (t of d.types; track t.courseId) {
          <details data-test="rt-type">
            <summary>
              <span class="grow">{{ t.courseTitle }}</span>
              <span class="muted">{{ 'development.rating.count' | transloco: { n: t.count, of: t.attended } }}</span>
              <b data-test="rt-average">{{ t.average ?? ('development.rating.hidden' | transloco) }}</b>
            </summary>
            <table>
              <thead><tr><th scope="col">{{ 'development.rating.event' | transloco }}</th><th scope="col">{{ 'development.mine.last' | transloco }}</th>
                <th scope="col" class="n">{{ 'development.rating.answers' | transloco }}</th><th scope="col" class="n">{{ 'development.rating.avgCol' | transloco }}</th></tr></thead>
              <tbody>
                @for (e of t.events; track e.eventId) {
                  <tr><td><button type="button" class="link" (click)="opened.set({ event: e, title: e.title || t.courseTitle })" data-test="rt-event">{{ e.title || t.courseTitle }}</button></td>
                    <td>{{ e.heldOn | kyivDate }}</td><td class="n">{{ 'development.rating.of' | transloco: { n: e.count, of: e.attended } }}</td>
                    <td class="n">{{ e.average ?? ('development.rating.hidden' | transloco) }}</td></tr>
                }
              </tbody>
            </table>
          </details>
        } @empty {
          <ui-empty-state icon="graduation" [title]="'development.rating.emptyTitle' | transloco" [description]="'development.rating.emptyText' | transloco" data-test="rt-empty" />
        }
      } @else { <p class="muted" data-test="rt-loading">{{ 'app.loading' | transloco }}</p> }
    }
    @if (opened(); as o) {
      <ui-drawer [title]="o.title" [subtitle]="(o.event.heldOn | kyivDate) ?? ''" [width]="560" (closed)="opened.set(null)"><app-event-rating [eventId]="o.event.eventId" /></ui-drawer>
    }
  `,
  styles: `
    .bar { margin-bottom: 12px; max-width: 160px; }
    .muted { color: var(--ui-mute); font-size: 13px; }
    .grow { flex: 1; font-weight: 500; }
    details { border-bottom: 1px solid var(--ui-line); font-size: 13px; }
    summary { display: flex; gap: 16px; align-items: baseline; padding: 10px 4px; cursor: pointer; }
    summary:focus-visible { outline: 2px solid var(--ui-focus); }
    table { width: 100%; border-collapse: collapse; margin: 0 0 12px; }
    th, td { text-align: left; padding: 6px 10px; border-bottom: 1px solid var(--ui-line); }
    .n { text-align: right; font-variant-numeric: tabular-nums; }
    .link { border: 0; background: none; padding: 0; color: var(--ui-acc); font: inherit; cursor: pointer; text-align: left; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TrainingRatings {
  private readonly api = inject(DevelopmentService);
  private readonly thisYear = Number(kyivDay(new Date().toISOString()).slice(0, 4));
  private readonly state = listState('training-ratings', { year: '' });
  protected readonly years = Array.from({ length: 4 }, (_, i) => this.thisYear - i);
  protected readonly year = computed(() => (this.years.includes(Number(this.state.v('year'))) ? Number(this.state.v('year')) : this.thisYear));
  protected readonly data = signal<LearningRatingsDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly off = signal(false);
  protected readonly opened = signal<{ event: LearningRatedEventDto; title: string } | null>(null);
  private seq = 0;

  constructor() { this.load(); }

  protected setYear(year: string): void {
    void this.state.set({ year: Number(year) === this.thisYear ? '' : year });
    this.load();
  }

  protected load(): void {
    const id = ++this.seq;
    this.data.set(null);
    this.failed.set(false);
    this.api.listTrainingRatings({ year: this.year() }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (d) => { if (id === this.seq) this.data.set(d); },
      error: (e: unknown) => {
        if (id !== this.seq) return;
        if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); else this.failed.set(true);
      },
    });
  }
}
