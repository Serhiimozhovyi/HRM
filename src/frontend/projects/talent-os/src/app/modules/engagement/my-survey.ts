import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { EngagementService } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { EngagementFeatures, FORM_STYLES, problemText, quiet } from './engagement-common';

/** Моя відповідь на eNPS: одна оцінка й необов'язковий коментар. Після надсилання не змінюється, бо система не знає, яка відповідь чия. */
@Component({
  selector: 'app-my-survey',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, UiFormField],
  template: `
    @if (!loaded()) { <p class="hint" role="status">{{ 'app.loading' | transloco }}</p> }
    @else if (features.survey(); as s) {
      <ui-page-header [title]="s.title" [subtitle]="'engagement.my.until' | transloco: { date: (s.endsOn | kyivDate) }" />
      @if (s.answered || sent()) { <ui-empty-state icon="check" [title]="'engagement.my.thanks' | transloco" [description]="'engagement.my.thanksText' | transloco: { n: s.minGroup }" data-test="survey-done" /> }
      @else {
        <form class="form box" (submit)="$event.preventDefault(); send(s.id)">
          <fieldset>
            <legend>{{ 'engagement.my.question' | transloco }}</legend>
            <div class="scale">
              @for (n of scores; track n) {
                <label [class.on]="score() === n"><input type="radio" name="score" [value]="n" [checked]="score() === n" (change)="score.set(n)" [attr.data-test]="'score-' + n" />{{ n }}</label>
              }
            </div>
            <div class="ends"><span>{{ 'engagement.my.never' | transloco }}</span><span>{{ 'engagement.my.surely' | transloco }}</span></div>
          </fieldset>
          <ui-form-field #c [label]="'engagement.my.comment' | transloco" [hint]="'engagement.my.commentHint' | transloco: { n: s.minGroup }">
            <textarea [id]="c.controlId" rows="4" maxlength="2000" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="survey-comment"></textarea>
          </ui-form-field>
          <p class="note">{{ 'engagement.my.anonymous' | transloco: { n: s.minGroup } }}</p>
          @if (error()) { <p class="error" role="alert" data-test="survey-error">{{ error() }}</p> }
          <div class="row"><button uiButton variant="primary" type="submit" [disabled]="busy() || score() === null" data-test="survey-send">{{ 'engagement.my.send' | transloco }}</button></div>
        </form>
      }
    } @else {
      <ui-page-header [title]="'engagement.my.title' | transloco" />
      <ui-empty-state icon="info" [title]="'engagement.my.none' | transloco" data-test="survey-none" />
    }
  `,
  styles: [FORM_STYLES, `
    .box { max-width: 680px; border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 20px; }
    fieldset { border: 0; margin: 0; padding: 0; } legend { font-size: 15px; font-weight: 600; padding: 0; margin-bottom: 12px; }
    .scale { display: grid; grid-template-columns: repeat(11, 1fr); gap: 6px; }
    .scale label { display: flex; align-items: center; justify-content: center; height: 40px; border: 1px solid var(--ui-line-2); border-radius: var(--ui-r); cursor: pointer; font-size: 14px; position: relative; }
    .scale label:hover { background: var(--ui-hover); } .scale label.on { background: var(--ui-acc-2); border-color: var(--ui-acc); color: var(--ui-acc); font-weight: 600; }
    .scale label:has(:focus-visible) { outline: 2px solid var(--ui-focus); outline-offset: 2px; }
    .scale input { position: absolute; inset: 0; opacity: 0; margin: 0; cursor: pointer; }
    .ends { display: flex; justify-content: space-between; color: var(--ui-mute); font-size: 12px; margin-top: 6px; }
    .note { font-size: 13px; color: var(--ui-ink-2); margin: 0; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MySurvey {
  private readonly api = inject(EngagementService);
  private readonly i18n = inject(TranslocoService);
  protected readonly features = inject(EngagementFeatures);
  protected readonly scores = Array.from({ length: 11 }, (_, i) => i);
  protected readonly loaded = signal(false);
  protected readonly score = signal<number | null>(null);
  protected readonly comment = signal('');
  protected readonly busy = signal(false);
  protected readonly sent = signal(false);
  protected readonly error = signal('');

  constructor() { void this.features.refresh().then(() => this.loaded.set(true)); }

  protected send(surveyId: string): void {
    const score = this.score();
    if (score === null || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.api.answerEnps({ body: { surveyId, score, comment: this.comment().trim() || null } }, quiet()).subscribe({
      next: () => { this.sent.set(true); this.score.set(null); this.comment.set(''); void this.features.refresh(); },
      error: (e: unknown) => { this.busy.set(false); this.error.set(problemText(this.i18n, e)); },
    });
  }
}
