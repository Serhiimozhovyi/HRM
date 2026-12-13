import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MyGroupFeedbackDto, PsychologyService } from 'api';
import { UiButton, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PSYCH_STYLES } from '../psych/psych-common';

/**
 * Анонімне опитування після заходу (TDD «Психологія, зріз 3», PR 5) у «Моїх записах»: оцінка 1–5 і коментар (якщо дозволено).
 * Відповідь не пов'язана з людиною; одна на захід. Тогл вимкнено чи модуль недоступний — блок не показується.
 */
@Component({
  selector: 'app-my-group-feedback',
  imports: [TranslocoPipe, UiButton, KyivDatePipe],
  template: `
    @for (f of items(); track f.eventId) {
      <section class="card stack" style="margin-bottom: 12px" data-test="feedback-form">
        <strong>{{ 'care.feedback.title' | transloco: { title: f.title, date: (f.startsAt | kyivDate) } }}</strong>
        <p class="ui-mute small">{{ 'care.feedback.anonymous' | transloco: { date: (f.closesAt | kyivDate) } }}</p>
        <div class="row" role="radiogroup" [attr.aria-label]="'care.feedback.score' | transloco">
          @for (s of scores; track s) {
            <button uiButton size="sm" type="button" role="radio" [attr.aria-checked]="score(f) === s" [variant]="score(f) === s ? 'primary' : 'secondary'"
                    (click)="setScore(f, s)" [attr.data-test]="'score-' + s">{{ s }}</button>
          }
        </div>
        @if (f.commentsEnabled) {
          <textarea maxlength="2000" [attr.aria-label]="'care.feedback.comment' | transloco" [placeholder]="'care.feedback.comment' | transloco"
                    (input)="setComment(f, $any($event.target).value)" data-test="feedback-text"></textarea>
        }
        <div class="row">
          <button uiButton variant="primary" size="sm" type="button" [disabled]="!score(f)" (click)="submit(f)" data-test="feedback-submit">
            {{ 'care.feedback.submit' | transloco }}</button>
        </div>
      </section>
    }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyGroupFeedback implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly scores = [1, 2, 3, 4, 5];
  protected readonly items = signal<MyGroupFeedbackDto[]>([]);
  private readonly scoresBy = signal<Record<string, number>>({});
  private readonly comments: Record<string, string> = {};

  ngOnInit(): void { this.load(); }

  private load(): void {
    this.api.listMyPsychGroupFeedback().subscribe({ next: (r) => this.items.set(r), error: () => this.items.set([]) });
  }

  protected score(f: MyGroupFeedbackDto): number | undefined { return this.scoresBy()[f.eventId]; }
  protected setScore(f: MyGroupFeedbackDto, s: number): void { this.scoresBy.set({ ...this.scoresBy(), [f.eventId]: s }); }
  protected setComment(f: MyGroupFeedbackDto, v: string): void { this.comments[f.eventId] = v; }

  protected submit(f: MyGroupFeedbackDto): void {
    const score = this.score(f);
    if (!score) return;
    const comment = f.commentsEnabled ? this.comments[f.eventId]?.trim() || null : null;
    this.api.submitPsychGroupFeedback({ body: { eventId: f.eventId, score, comment } }).subscribe({
      next: () => { this.toast.success(this.i18n.translate('care.feedback.thanks')); this.items.set(this.items().filter((x) => x.eventId !== f.eventId)); },
      error: () => this.load(),
    });
  }
}
