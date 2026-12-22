import { HttpContext } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningEventRatingDto } from 'api';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';

/** Оцінка проведеного заходу для координатора (БВ-3, `development.events.manage`): кількість, від порога — середнє й коментарі без авторів. */
@Component({
  selector: 'app-event-rating',
  imports: [TranslocoPipe],
  template: `
    @if (data(); as r) {
      <h3>{{ 'development.rating.title' | transloco }}</h3>
      <p data-test="er-count">{{ 'development.rating.count' | transloco: { n: r.count, of: r.attended } }}</p>
      @if (r.average !== null) {
        <p data-test="er-average">{{ 'development.rating.average' | transloco: { v: r.average } }}</p>
        @if (r.comments.length) {
          <h4>{{ 'development.rating.comments' | transloco }}</h4>
          <ul data-test="er-comments">@for (c of r.comments; track $index) { <li>{{ c }}</li> }</ul>
        }
      } @else if (+r.count > 0) { <p class="muted" data-test="er-few">{{ 'development.rating.few' | transloco: { min: r.minCount } }}</p> }
      <p class="muted">{{ 'development.rating.anonymous' | transloco }}</p>
    }
  `,
  styles: `
    h4 { font-size: 13px; margin: 8px 0 4px; }
    p { margin: 0 0 6px; }
    ul { margin: 0 0 8px; padding-left: 18px; }
    li { white-space: pre-line; overflow-wrap: anywhere; }
    .muted { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventRating {
  private readonly api = inject(DevelopmentService);
  readonly eventId = input.required<string>();
  protected readonly data = signal<LearningEventRatingDto | null>(null);

  constructor() {
    effect((onCleanup) => {
      const id = this.eventId();
      untracked(() => this.data.set(null));
      // Блок другорядний: вимкнено чи збій — картка заходу працює без нього.
      const sub = this.api.getTrainingEventRating({ id }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({ next: (r) => this.data.set(r), error: () => this.data.set(null) });
      onCleanup(() => sub.unsubscribe());
    });
  }
}
