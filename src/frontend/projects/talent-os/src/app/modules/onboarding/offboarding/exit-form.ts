import { ChangeDetectionStrategy, Component, computed, input, model } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ExitReasonDto, FormDto } from 'api';

/** Ключі обов'язкових запитань без відповіді. */
export function missingAnswers(form: FormDto, answers: Record<string, unknown>): string[] {
  return form.questions
    .filter((q) => q.required && (answers[q.key] === undefined || answers[q.key] === '' || (typeof answers[q.key] === 'string' && !(answers[q.key] as string).trim())))
    .map((q) => q.key);
}

/** Відповіді без порожніх текстових полів. */
export function cleanAnswers(answers: Record<string, unknown>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(answers).filter(([, v]) => !(typeof v === 'string' && !v.trim())));
}

/** Заповнення анкети звільнення: шкала 1–5, так/ні, причина з довідника, текст. Відповіді віддає двосторонній `answers`. */
@Component({
  selector: 'app-exit-form',
  imports: [TranslocoPipe],
  template: `
    <form class="form" (submit)="$event.preventDefault()" novalidate [attr.data-test]="'exit-form-' + form().code">
      @for (q of form().questions; track q.key) {
        <fieldset [attr.data-test]="'q-' + q.key">
          <legend>{{ q.text }}@if (q.required) {<span class="req"> *</span>}</legend>
          @switch (q.type) {
            @case ('scale5') {
              <div class="scale" role="radiogroup" [attr.aria-label]="q.text">
                @for (n of scale; track n) {
                  <label [class.on]="answers()[q.key] === n">
                    <input type="radio" [name]="id + q.key" [value]="n" [checked]="answers()[q.key] === n" (change)="set(q.key, n)" /> {{ n }}
                  </label>
                }
              </div>
            }
            @case ('yes_no') {
              <div class="scale" role="radiogroup" [attr.aria-label]="q.text">
                <label [class.on]="answers()[q.key] === true"><input type="radio" [name]="id + q.key" [checked]="answers()[q.key] === true" (change)="set(q.key, true)" /> {{ 'app.yes' | transloco }}</label>
                <label [class.on]="answers()[q.key] === false"><input type="radio" [name]="id + q.key" [checked]="answers()[q.key] === false" (change)="set(q.key, false)" /> {{ 'app.no' | transloco }}</label>
              </div>
            }
            @case ('reason') {
              <select [attr.aria-label]="q.text" (change)="set(q.key, $any($event.target).value)" [attr.data-test]="'reason-' + q.key">
                <option value="">—</option>
                @for (r of reasons(); track r.code) { <option [value]="r.code" [selected]="answers()[q.key] === r.code">{{ r.title }}</option> }
              </select>
            }
            @default {
              <textarea rows="2" maxlength="2000" [attr.aria-label]="q.text" [value]="text(q.key)" (input)="set(q.key, $any($event.target).value)"></textarea>
            }
          }
          @if (invalid().has(q.key)) { <span class="err" role="alert">{{ 'app.required' | transloco }}</span> }
        </fieldset>
      }
    </form>
  `,
  styles: `
    .form { display: flex; flex-direction: column; gap: 14px; }
    fieldset { border: 0; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 6px; }
    legend { font-size: 13px; font-weight: 500; padding: 0; margin-bottom: 6px; }
    .req { color: var(--ui-bad); }
    .scale { display: flex; gap: 6px; }
    .scale label { border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 5px 12px; cursor: pointer; font-size: 13px; display: flex; gap: 6px; align-items: center; }
    .scale label.on { background: var(--ui-acc-2); border-color: var(--ui-acc); color: var(--ui-acc); font-weight: 600; }
    .scale input { position: absolute; opacity: 0; pointer-events: none; }
    .scale label:focus-within { outline: 2px solid var(--ui-acc); outline-offset: 1px; }
    textarea, select { border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 8px 10px; font: 400 13px var(--ui-sans); background: var(--ui-bg); }
    textarea { resize: vertical; }
    select { max-width: 420px; }
    .err { font-size: 12px; color: var(--ui-bad); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitForm {
  readonly form = input.required<FormDto>();
  readonly reasons = input<ExitReasonDto[]>([]);
  readonly answers = model<Record<string, unknown>>({});
  readonly invalid = input<ReadonlySet<string>>(new Set<string>());

  protected readonly scale = [1, 2, 3, 4, 5];
  protected readonly id = `ef-${Math.random().toString(36).slice(2, 8)}-`;

  protected set(key: string, value: unknown): void { this.answers.update((a) => ({ ...a, [key]: value })); }
  protected text(key: string): string { const v = this.answers()[key]; return typeof v === 'string' ? v : ''; }
}

/** Перегляд відповідей анкети (лише тим, хто має право читати індивідуальні відповіді). */
@Component({
  selector: 'app-exit-answers',
  imports: [TranslocoPipe],
  template: `
    <dl class="ans" data-test="exit-answers">
      @for (r of rows(); track r.key) {
        <dt>{{ r.text }}</dt>
        <dd>
          @switch (r.type) {
            @case ('scale5') { <span class="ui-mono">{{ r.value }} / 5</span> }
            @case ('yes_no') { {{ (r.value ? 'app.yes' : 'app.no') | transloco }} }
            @default { {{ r.shown }} }
          }
        </dd>
      } @empty { <dd class="ui-mute">{{ 'offboarding.interview.noAnswers' | transloco }}</dd> }
    </dl>
  `,
  styles: `
    .ans { display: grid; grid-template-columns: 1fr 1fr; gap: 6px 16px; margin: 0; font-size: 13px; }
    dt { color: var(--ui-mute); } dd { margin: 0; white-space: pre-wrap; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitAnswers {
  readonly form = input<FormDto | null>(null);
  readonly answers = input<Record<string, unknown>>({});
  readonly reasons = input<ExitReasonDto[]>([]);

  protected readonly rows = computed(() => {
    const a = this.answers() ?? {};
    const reasons = new Map(this.reasons().map((r) => [r.code, r.title]));
    const known = this.form()?.questions ?? [];
    return known.filter((q) => a[q.key] !== undefined).map((q) => {
      const v = a[q.key];
      return { key: q.key, text: q.text, type: q.type, value: v, shown: q.type === 'reason' ? (reasons.get(String(v)) ?? String(v)) : String(v) };
    });
  });
}
