import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { LearningAssignmentDto, LearningCompletionDto } from 'api';
import { UiButton, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { DEV_STYLES, STATUS_TONE, hoursLabel, num } from './development-common';

/** Безпечне посилання на курс у LMS: лише https. */
export const safeUrl = (u: string | null | undefined): string | null => (u && /^https:\/\//i.test(u) ? u : null);

/** Картка призначеного чи рекомендованого курсу («Моє навчання»): назва, LMS/HRM, години, дедлайн, статус, «Почати» і «Відкрити в LMS». */
@Component({
  selector: 'app-assignment-card',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiStatusBadge],
  template: `
    @let a = assignment();
    <article class="course" data-test="assignment-card" [attr.data-status]="a.displayStatus">
      <div class="body">
        <span class="title" data-test="course-title">{{ a.courseTitle }}</span>
        <span class="mute small">
          {{ (a.fromLms ? 'development.source.lms' : 'development.source.hrm') | transloco }} ·
          {{ 'development.format.' + a.format | transloco }} · {{ hours(a.hours) }}
          @if (a.dueOn) { · <span data-test="due">{{ 'development.mine.dueUntil' | transloco: { date: (a.dueOn | kyivDate) } }}</span> }
        </span>
      </div>
      <ui-status-badge [tone]="tone(a.displayStatus)" data-test="status">{{ 'development.status.' + a.displayStatus | transloco }}</ui-status-badge>
      @if (canStart()) {
        <button uiButton variant="primary" size="sm" type="button" [disabled]="busy()" (click)="start.emit(a)" data-test="start">{{ 'development.mine.start' | transloco }}</button>
      }
      @if (url(); as u) {
        <a uiButton size="sm" [href]="u" target="_blank" rel="noopener noreferrer" data-test="open-lms">{{ 'development.mine.openLms' | transloco }}</a>
      }
    </article>
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssignmentCard {
  readonly assignment = input.required<LearningAssignmentDto>();
  readonly busy = input(false);
  readonly start = output<LearningAssignmentDto>();
  protected readonly hours = hoursLabel;
  protected readonly tone = (s: string) => STATUS_TONE[s] ?? 'neutral';
  protected canStart(): boolean { const a = this.assignment(); return a.kind === 'recommended' && a.status === 'assigned'; }
  protected url(): string | null { return safeUrl(this.assignment().courseUrl); }
}

/** Таблиця проходжень: дата, години, оцінка (лише там, де її віддає сервер), джерело. */
@Component({
  selector: 'app-completions-table',
  imports: [TranslocoPipe, KyivDatePipe],
  template: `
    @if (items().length === 0) {
      <p class="mute" data-test="completions-empty">{{ 'development.completions.empty' | transloco }}</p>
    } @else {
      <table class="t" data-test="completions">
        <caption class="ui-sr-only">{{ 'development.completions.title' | transloco }}</caption>
        <thead><tr>
          <th scope="col">{{ 'development.completions.course' | transloco }}</th>
          <th scope="col">{{ 'development.completions.date' | transloco }}</th>
          <th scope="col" class="num">{{ 'development.completions.hours' | transloco }}</th>
          @if (withScore()) { <th scope="col" class="num">{{ 'development.completions.score' | transloco }}</th> }
          <th scope="col">{{ 'development.completions.source' | transloco }}</th>
        </tr></thead>
        <tbody>
          @for (c of items(); track c.id) {
            <tr data-test="completion-row">
              <td>{{ c.courseTitle }}</td>
              <td class="ui-mono">{{ c.completedOn | kyivDate }}</td>
              <td class="num">{{ hours(c.hours) }}</td>
              @if (withScore()) { <td class="num">{{ c.score === null ? '—' : num(c.score) }}</td> }
              <td>{{ 'development.completionSource.' + c.source | transloco }}@if (c.lmsConfirmed) { <span class="chip ok"> {{ 'development.completions.confirmed' | transloco }}</span> }</td>
            </tr>
          }
        </tbody>
      </table>
    }
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CompletionsTable {
  readonly items = input.required<readonly LearningCompletionDto[]>();
  readonly withScore = input(false);
  protected readonly hours = hoursLabel;
  protected readonly num = num;
}
