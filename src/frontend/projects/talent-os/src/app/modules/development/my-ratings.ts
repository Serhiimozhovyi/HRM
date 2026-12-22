import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningMyRatingDto } from 'api';
import { UiButton, UiFormField, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';

const STARS = [1, 2, 3, 4, 5];
const MAX_COMMENT = 1000;

/**
 * «Оцініть навчання» на «Моєму навчанні» (БВ-3): проведені заходи, де людина була. Оцінка 1–5 і необов'язковий коментар; до кінця строку оцінку можна
 * змінити. Прямо сказано, що побачить координатор. Немає що оцінювати або функцію вимкнено — блока немає.
 */
@Component({
  selector: 'app-my-ratings',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiFormField],
  template: `
    @if (failed()) {
      <p class="muted" data-test="rate-failed">{{ 'development.rating.failed' | transloco }} <button uiButton size="sm" type="button" (click)="load()">{{ 'manager.failed.retry' | transloco }}</button></p>
    } @else if (items().length) {
      <section data-test="my-ratings">
        <h2>{{ 'development.rating.mineTitle' | transloco }}</h2>
        <p class="muted">{{ 'development.rating.mineText' | transloco }}</p>
        <ul>
          @for (r of items(); track r.eventId) {
            <li data-test="my-rating">
              <div class="row">
                <span class="grow"><b>{{ r.title || r.courseTitle }}</b> <span class="muted">{{ r.heldOn | kyivDate }}</span></span>
                @if (r.stars !== null) { <span data-test="my-stars">{{ 'development.rating.yours' | transloco: { n: r.stars } }}</span> }
                @if (open() !== r.eventId) {
                  <button uiButton size="sm" type="button" [variant]="r.stars === null ? 'primary' : 'ghost'" (click)="edit(r)" [attr.aria-label]="((r.stars === null ? 'development.rating.rate' : 'development.rating.change') | transloco) + ': ' + (r.title || r.courseTitle)" data-test="rate-open">{{ (r.stars === null ? 'development.rating.rate' : 'development.rating.change') | transloco }}</button>
                }
              </div>
              @if (open() === r.eventId) {
                <form (submit)="$event.preventDefault(); save(r)" data-test="rate-form">
                  <fieldset>
                    <legend>{{ 'development.rating.question' | transloco }}</legend>
                    @for (n of all; track n) {
                      <label><input type="radio" name="stars" [value]="n" [checked]="stars() === n" (change)="stars.set(n)" [attr.data-test]="'star-' + n" /> {{ 'development.rating.star.' + n | transloco }}</label>
                    }
                  </fieldset>
                  <ui-form-field [label]="'development.rating.comment' | transloco" [hint]="'development.rating.commentHint' | transloco" #fc>
                    <textarea [id]="fc.controlId" rows="3" [attr.maxlength]="max" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="rate-comment"></textarea>
                  </ui-form-field>
                  <div class="row">
                    <button uiButton variant="primary" type="submit" [disabled]="saving() || stars() === null" data-test="rate-save">{{ 'development.rating.save' | transloco }}</button>
                    <button uiButton variant="ghost" type="button" [disabled]="saving()" (click)="open.set(null)">{{ 'development.rating.cancel' | transloco }}</button>
                    <span class="muted">{{ 'development.rating.until' | transloco }} {{ r.rateUntil | kyivDate }}</span>
                  </div>
                </form>
              }
            </li>
          }
        </ul>
      </section>
    }
  `,
  styles: `
    section { margin-bottom: 24px; }
    h2 { font-size: 15px; margin: 0 0 4px; }
    p { margin: 0 0 8px; font-size: 13px; }
    ul { list-style: none; margin: 0; padding: 0; font-size: 13px; }
    li { border-bottom: 1px solid var(--ui-line); padding: 10px 0; }
    .row { display: flex; gap: 10px; align-items: center; flex-wrap: wrap; }
    .grow { flex: 1; }
    form { display: flex; flex-direction: column; gap: 12px; margin-top: 10px; max-width: 620px; }
    fieldset { border: 0; margin: 0; padding: 0; display: flex; gap: 14px; flex-wrap: wrap; }
    legend { padding: 0 0 6px; font-weight: 500; }
    label { cursor: pointer; }
    .muted { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyRatings {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);
  protected readonly all = STARS;
  protected readonly max = MAX_COMMENT;
  protected readonly items = signal<LearningMyRatingDto[]>([]);
  protected readonly failed = signal(false);
  protected readonly open = signal<string | null>(null);
  protected readonly stars = signal<number | null>(null);
  protected readonly comment = signal('');
  protected readonly saving = signal(false);

  constructor() { this.load(); }

  protected load(): void {
    this.api.listMyTrainingRatings(undefined, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (r) => { this.items.set(r); this.failed.set(false); },
      // 404 — оцінювання чи модуль вимкнено: блока просто немає.
      error: (e: unknown) => this.failed.set(!(e instanceof HttpErrorResponse && e.status === 404)),
    });
  }

  protected edit(r: LearningMyRatingDto): void {
    this.stars.set(r.stars === null ? null : Number(r.stars));
    this.comment.set(r.comment ?? '');
    this.open.set(r.eventId);
  }

  protected save(r: LearningMyRatingDto): void {
    const stars = this.stars();
    if (stars === null || this.saving()) return;
    this.saving.set(true);
    this.api.rateTrainingEvent({ eventId: r.eventId, body: { stars, comment: this.comment().trim() || null } }).subscribe({
      next: (saved) => {
        this.items.update((list) => list.map((x) => (x.eventId === saved.eventId ? saved : x)));
        this.saving.set(false);
        this.open.set(null);
        this.toast.success(this.t.translate('development.rating.saved'));
      },
      // Помилку показує загальний перехоплювач; строк міг минути — список перечитується, введене лишається.
      error: () => { this.saving.set(false); this.load(); },
    });
  }
}
