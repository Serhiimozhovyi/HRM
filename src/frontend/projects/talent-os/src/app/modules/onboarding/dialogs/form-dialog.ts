import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { FormDto, FormQuestionDto, OnboardingService } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';
import { asksComment, trimOrNull } from '../common';

/**
 * Анкета контрольної точки за шаблоном: шкали 1–5, так/ні, текст. Відповідь надсилається один раз.
 * `onPaper` — кадровик вносить паперову анкету працівника (позначка «з паперу»).
 */
@Component({
  selector: 'app-form-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="form()?.title ?? ('onboarding.form.title' | transloco)" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      @if (form(); as f) {
        @if (onPaper()) { <p class="notice" data-test="paper-note">{{ 'onboarding.form.paperNote' | transloco }}</p> }
        <form id="onb-form" (submit)="$event.preventDefault(); submit()" novalidate>
          @for (q of f.questions; track q.key) {
            <fieldset [attr.data-test]="'q-' + q.key">
              <legend>{{ q.text }}@if (q.required) {<span class="req"> *</span>}</legend>
              @switch (q.type) {
                @case ('scale5') {
                  <div class="scale" role="radiogroup" [attr.aria-label]="q.text">
                    @for (n of scale; track n) {
                      <label [class.on]="answers()[q.key] === n">
                        <input type="radio" [name]="q.key" [value]="n" [checked]="answers()[q.key] === n" (change)="set(q, n)" /> {{ n }}
                      </label>
                    }
                  </div>
                }
                @case ('yes_no') {
                  <div class="scale" role="radiogroup" [attr.aria-label]="q.text">
                    <label [class.on]="answers()[q.key] === true"><input type="radio" [name]="q.key" [checked]="answers()[q.key] === true" (change)="set(q, true)" /> {{ 'app.yes' | transloco }}</label>
                    <label [class.on]="answers()[q.key] === false"><input type="radio" [name]="q.key" [checked]="answers()[q.key] === false" (change)="set(q, false)" /> {{ 'app.no' | transloco }}</label>
                  </div>
                }
                @default {
                  <textarea rows="2" maxlength="2000" [attr.aria-label]="q.text" (input)="set(q, $any($event.target).value)"></textarea>
                }
              }
              @if (invalid().has(q.key)) { <span class="err" role="alert">{{ 'app.required' | transloco }}</span> }
            </fieldset>
          }
          @if (!asksComment(f)) {
          <ui-form-field #cm [label]="'onboarding.form.comment' | transloco">
            <textarea [id]="cm.controlId" rows="2" maxlength="2000" (input)="comment.set($any($event.target).value)" data-test="form-comment"></textarea>
          </ui-form-field>
          }
        </form>
      } @else if (failed()) {
        <p class="ui-mute">{{ 'onboarding.form.loadFailed' | transloco }}</p>
      }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="submit" form="onb-form" [disabled]="!form() || busy()" data-test="form-submit">{{ 'onboarding.form.submit' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `
    form { display: flex; flex-direction: column; gap: 14px; }
    fieldset { border: 0; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 6px; }
    legend { font-size: 13px; font-weight: 500; padding: 0; margin-bottom: 6px; }
    .req { color: var(--ui-bad); }
    .scale { display: flex; gap: 6px; }
    .scale label { border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 5px 12px; cursor: pointer; font-size: 13px; display: flex; gap: 6px; align-items: center; }
    .scale label.on { background: var(--ui-acc-2); border-color: var(--ui-acc); color: var(--ui-acc); font-weight: 600; }
    .scale input { position: absolute; opacity: 0; pointer-events: none; }
    .scale label:focus-within { outline: 2px solid var(--ui-acc); outline-offset: 1px; }
    textarea { border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 8px 10px; font: 400 13px var(--ui-sans); resize: vertical; }
    .err { font-size: 12px; color: var(--ui-bad); }
    .notice { margin: 0; border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FormDialog implements OnInit {
  readonly checkpointId = input.required<string>();
  readonly formCode = input.required<string>();
  readonly onPaper = input(false);

  readonly submitted = output<void>();
  readonly closed = output<void>();

  private readonly api = inject(OnboardingService);
  protected readonly form = signal<FormDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly scale = [1, 2, 3, 4, 5];
  protected readonly answers = signal<Record<string, unknown>>({});
  protected readonly invalid = signal<Set<string>>(new Set());
  protected readonly asksComment = asksComment;
  protected readonly comment = signal('');

  ngOnInit(): void {
    this.api.getOnboardingForm({ code: this.formCode() }).subscribe({ next: (f) => this.form.set(f), error: () => this.failed.set(true) });
  }

  protected set(q: FormQuestionDto, value: unknown): void {
    this.answers.update((a) => ({ ...a, [q.key]: value }));
    if (this.invalid().has(q.key)) this.invalid.update((s) => { const n = new Set(s); n.delete(q.key); return n; });
  }

  protected submit(): void {
    const f = this.form();
    if (!f || this.busy()) return;
    const a = this.answers();
    const missing = f.questions.filter((q) => q.required && (a[q.key] === undefined || (typeof a[q.key] === 'string' && !(a[q.key] as string).trim())));
    this.invalid.set(new Set(missing.map((q) => q.key)));
    if (missing.length) return;
    const answers = Object.fromEntries(Object.entries(a).filter(([, v]) => !(typeof v === 'string' && !v.trim())));
    this.busy.set(true);
    this.api.submitOnboardingResponse({
      id: this.checkpointId(), body: { formCode: f.code, answers, comment: trimOrNull(this.comment()), onPaper: this.onPaper() },
    }).subscribe({ next: () => { this.busy.set(false); this.submitted.emit(); }, error: () => this.busy.set(false) });
  }
}
