import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { NgTemplateOutlet } from '@angular/common';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningAssignmentDto, LearningMineDto } from 'api';
import { UiButton, UiEmptyState, UiPageHeader, UiStatusBadge } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { MyRatings } from './my-ratings';
import { kyivDate, kyivTime } from './kyiv-time';

const TONES: Record<string, 'ok' | 'warn' | 'bad' | 'neutral'> = { expired: 'bad', missing: 'warn', expiring: 'warn', valid: 'ok', overdue: 'bad' };

/** Адреса з довідника чи заходу відкривається лише як https: решта показується текстом. */
export function safeUrl(v: string | null | undefined): string | null {
  const s = v?.trim() ?? '';
  // Адреса з текстом поруч («https://… код 123») — не адреса: інакше код потрапив би в посилання.
  if (!s || /\s/.test(s)) return null;
  try { return new URL(s).protocol === 'https:' ? s : null; } catch { return null; }
}

/**
 * «Моє навчання» (`/me/learning`, `development.learning.self`; ТЗ 7 БВ-1, ТЗ 8 БВ-21): найближчий захід, обов'язкові види зі строком дії,
 * призначені й рекомендовані курси, програми та пройдене. Лише власні дані.
 */
@Component({
  selector: 'app-my-learning',
  imports: [TranslocoPipe, RouterLink, NgTemplateOutlet, KyivDatePipe, UiButton, UiPageHeader, UiEmptyState, UiStatusBadge, MyRatings],
  template: `
    <ui-page-header [title]="'development.mine.title' | transloco" [subtitle]="data()?.position ?? ''">
      <a routerLink="/me/idp" data-test="mine-plan">{{ 'devTeam.mine.title' | transloco }}</a>
    </ui-page-header>
    @if (off()) {
      <ui-empty-state icon="graduation" [title]="'development.mine.offTitle' | transloco" [description]="'development.mine.offText' | transloco" data-test="mine-off" />
    } @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'development.fact.failedTitle' | transloco" [description]="'development.fact.failedText' | transloco" data-test="mine-failed">
        <button uiButton type="button" (click)="load()" data-test="mine-retry">{{ 'manager.failed.retry' | transloco }}</button>
      </ui-empty-state>
    } @else if (data(); as d) {
      @if (!d.linked) {
        <ui-empty-state icon="graduation" [title]="'development.mine.unlinkedTitle' | transloco" [description]="'development.mine.unlinkedText' | transloco" data-test="mine-unlinked" />
      } @else if (empty()) {
        <ui-empty-state icon="graduation" [title]="'development.mine.emptyTitle' | transloco" [description]="'development.mine.emptyText' | transloco" data-test="mine-empty" />
      } @else {
        @if (d.nextEvent; as e) {
          <section class="next" data-test="mine-next">
            <h2>{{ 'development.mine.next' | transloco }}</h2>
            <p class="course">{{ e.courseTitle }}@if (e.status === 'in_progress') { <ui-status-badge tone="ok">{{ 'development.events.st.in_progress' | transloco }}</ui-status-badge> }</p>
            <dl>
              <dt>{{ 'development.myEvent.when' | transloco }}</dt>
              <dd>{{ date(e.startsAt) }}, {{ time(e.startsAt) }} – @if (date(e.endsAt) !== date(e.startsAt)) { {{ date(e.endsAt) }}, }{{ time(e.endsAt) }}</dd>
              @if (e.location) { <dt>{{ 'development.events.f.location' | transloco }}</dt><dd>{{ e.location }}</dd> }
              @if (e.onlineLinkText) {
                <dt>{{ 'development.mine.link' | transloco }}</dt>
                <dd>@if (url(e.onlineLinkText); as u) { <a [href]="u" target="_blank" rel="noopener noreferrer" data-test="mine-next-link">{{ u }}</a> } @else { {{ e.onlineLinkText }} }</dd>
              }
              @if (e.responsibleName) { <dt>{{ 'development.events.f.responsible' | transloco }}</dt><dd>{{ e.responsibleName }}</dd> }
            </dl>
          </section>
        }

        <app-my-ratings />

        @if (d.mandatoryTypes.length) {
          <section>
            <h2>{{ 'development.mine.types' | transloco }}</h2>
            <table class="grid" data-test="mine-types">
              <thead><tr>
                <th scope="col">{{ 'development.need.col.course' | transloco }}</th><th scope="col">{{ 'development.mine.state' | transloco }}</th>
                <th scope="col">{{ 'development.mine.last' | transloco }}</th><th scope="col">{{ 'development.mine.validUntil' | transloco }}</th>
                <th scope="col">{{ 'development.mine.enrolled' | transloco }}</th>
              </tr></thead>
              <tbody>
                @for (t of d.mandatoryTypes; track t.courseId) {
                  <tr [attr.data-state]="t.state">
                    <td>{{ t.courseTitle }}</td>
                    <td><ui-status-badge [tone]="tone(t.state)">{{ 'development.mine.st.' + t.state | transloco }}</ui-status-badge></td>
                    <td>@if (t.lastCompletedOn) { {{ t.lastCompletedOn | kyivDate }} } @else { — }</td>
                    <td>@if (t.validUntil) { {{ t.validUntil | kyivDate }} } @else if (t.lastCompletedOn) { {{ 'development.mine.forever' | transloco }} } @else { — }</td>
                    <td>@if (t.nextEventAt) { {{ date(t.nextEventAt) }}, {{ time(t.nextEventAt) }} } @else { — }</td>
                  </tr>
                }
              </tbody>
            </table>
          </section>
        }

        @if (d.mandatory.length) { <ng-container [ngTemplateOutlet]="courses" [ngTemplateOutletContext]="{ $implicit: d.mandatory, key: 'mandatory' }" /> }
        @if (d.recommended.length) { <ng-container [ngTemplateOutlet]="courses" [ngTemplateOutletContext]="{ $implicit: d.recommended, key: 'recommended' }" /> }

        @if (d.programs.length) {
          <section>
            <h2>{{ 'development.mine.programs' | transloco }}</h2>
            @for (p of d.programs; track p.enrolmentId) {
              <details data-test="mine-program">
                <summary>{{ p.title }} <span class="muted">{{ 'development.mine.progress' | transloco: { done: p.mandatoryDone, total: p.mandatoryTotal } }}</span></summary>
                <ul>
                  @for (c of p.courses; track c.courseId) {
                    <li>{{ c.title }} — @if (c.done) { {{ 'development.mine.done' | transloco }} } @else if (c.dueOn) { {{ 'development.mine.due' | transloco }} {{ c.dueOn | kyivDate }} } @else { {{ 'development.mine.notDone' | transloco }} }</li>
                  }
                </ul>
              </details>
            }
          </section>
        }

        @if (d.completed.length) {
          <section>
            <h2>{{ 'development.mine.completed' | transloco }}</h2>
            <table class="grid" data-test="mine-completed">
              <thead><tr><th scope="col">{{ 'development.work.course' | transloco }}</th><th scope="col">{{ 'development.mine.last' | transloco }}</th>
                <th scope="col" class="n">{{ 'development.mine.hours' | transloco }}</th><th scope="col" class="n">{{ 'development.mine.score' | transloco }}</th></tr></thead>
              <tbody>
                @for (c of d.completed; track c.id) {
                  <tr><td>{{ c.courseTitle }}</td><td>{{ c.completedOn | kyivDate }}</td><td class="n">{{ c.hours ?? '—' }}</td><td class="n">{{ c.score ?? '—' }}</td></tr>
                }
              </tbody>
            </table>
          </section>
        }
      }
    } @else { <p class="muted" data-test="mine-loading">{{ 'app.loading' | transloco }}</p> }

    <ng-template #courses let-items let-key="key">
      <section>
        <h2>{{ 'development.mine.' + key | transloco }}</h2>
        <table class="grid" [attr.data-test]="'mine-' + key">
          <thead><tr><th scope="col">{{ 'development.work.course' | transloco }}</th><th scope="col">{{ 'development.mine.state' | transloco }}</th>
            <th scope="col">{{ 'development.mine.dueOn' | transloco }}</th><th scope="col"><span class="sr">{{ 'development.mine.actions' | transloco }}</span></th></tr></thead>
          <tbody>
            @for (a of rows(items); track a.id) {
              <tr>
                <td>{{ a.courseTitle }}</td>
                <td><ui-status-badge [tone]="tone(a.displayStatus)">{{ 'development.mine.ast.' + a.displayStatus | transloco }}</ui-status-badge></td>
                <td>@if (a.dueOn) { {{ a.dueOn | kyivDate }} } @else { — }</td>
                <td class="act">
                  @if (url(a.courseUrl); as u) { <a [href]="u" target="_blank" rel="noopener noreferrer" [attr.aria-label]="('development.mine.open' | transloco) + ': ' + a.courseTitle">{{ 'development.mine.open' | transloco }}</a> }
                  @if (key === 'recommended' && a.status === 'assigned') {
                    <button uiButton type="button" [disabled]="busy() !== null" (click)="start(a)" [attr.aria-label]="('development.mine.start' | transloco) + ': ' + a.courseTitle" data-test="mine-start">{{ 'development.mine.start' | transloco }}</button>
                  }
                </td>
              </tr>
            }
          </tbody>
        </table>
      </section>
    </ng-template>
  `,
  styles: `
    section { margin-bottom: 24px; }
    h2 { font-size: 15px; margin: 0 0 8px; }
    .next { border: 1px solid var(--ui-line); border-left: 4px solid var(--ui-acc); border-radius: var(--ui-r); padding: 14px 16px; }
    .next .course { margin: 0 0 8px; font-size: 16px; font-weight: 600; }
    dl { display: grid; grid-template-columns: 160px 1fr; gap: 4px 12px; margin: 0; font-size: 13px; }
    dt { color: var(--ui-mute); }
    dd { margin: 0; }
    .grid { width: 100%; border-collapse: collapse; font-size: 13px; }
    .grid th, .grid td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); text-align: left; }
    .grid .n { text-align: right; font-variant-numeric: tabular-nums; }
    .act { text-align: right; }
    .act a { margin-right: 12px; }
    .muted { color: var(--ui-mute); }
    .sr { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); }
    details { border-bottom: 1px solid var(--ui-line); padding: 8px 0; font-size: 13px; }
    summary { cursor: pointer; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyLearning {
  private readonly api = inject(DevelopmentService);
  protected readonly data = signal<LearningMineDto | null>(null);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly busy = signal<string | null>(null);
  protected readonly empty = computed(() => {
    const d = this.data();
    return !!d && !d.nextEvent && [d.mandatoryTypes, d.mandatory, d.recommended, d.programs, d.completed].every((x) => x.length === 0);
  });
  protected readonly date = kyivDate;
  protected readonly time = kyivTime;
  protected readonly url = safeUrl;

  constructor() { this.load(); }

  protected tone(state: string) { return TONES[state] ?? 'neutral'; }
  protected rows(v: unknown): LearningAssignmentDto[] { return v as LearningAssignmentDto[]; }

  protected start(a: LearningAssignmentDto): void {
    if (this.busy()) return;
    this.busy.set(a.id);
    // Помилку показує загальний перехоплювач; стан перечитується в обох випадках.
    this.api.startMyLearning({ id: a.id }).subscribe({ next: () => this.settle(), error: () => this.settle() });
  }

  private settle(): void { this.busy.set(null); this.load(); }

  protected load(): void {
    this.api.getMyLearning(undefined, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (d) => { this.data.set(d); this.failed.set(false); },
      error: (e: unknown) => { if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); else if (!this.data()) this.failed.set(true); },
    });
  }
}
