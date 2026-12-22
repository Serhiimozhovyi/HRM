import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiDateInput, UiFormField } from 'ui';
import { ADMIN_STYLES, kyivToday, numOrNull } from '../admin/admin-common';

export interface CompletionDraft { completedOn: string; hours: string; score: string; note: string }
export const newCompletion = (): CompletionDraft => ({ completedOn: kyivToday(), hours: '', score: '', note: '' });

/** Перша помилка полів проходження (ключ тексту) або `null`. Межі ті самі, що на сервері. */
export function completionProblem(d: CompletionDraft): 'date' | 'hours' | 'score' | null {
  const inRange = (v: string, ok: (n: number) => boolean) => { const n = numOrNull(v); return v.trim() === '' || (n !== null && ok(n)); };
  if (!d.completedOn || d.completedOn > kyivToday()) return 'date';
  if (!inRange(d.hours, (n) => n > 0 && n <= 1000)) return 'hours';
  return inRange(d.score, (n) => n >= 0 && n <= 100) ? null : 'score';
}

export const completionBody = (d: CompletionDraft) => ({ completedOn: d.completedOn, hours: numOrNull(d.hours), score: numOrNull(d.score), note: d.note.trim() || null });

/** Поля проходження курсу: дата, години, оцінка, примітка. */
@Component({
  selector: 'app-completion-fields',
  imports: [TranslocoPipe, UiFormField, UiDateInput],
  template: `
    <div class="form">
      <ui-form-field #d [label]="'devAdmin.done.date' | transloco" [required]="true" [error]="problem() === 'date' ? ('devAdmin.done.dateBad' | transloco) : ''">
        <ui-date-input [inputId]="d.controlId" [value]="draft().completedOn" [max]="today" (valueChange)="patch({ completedOn: $event })" data-test="done-date" />
      </ui-form-field>
      <div class="two">
        <ui-form-field #h [label]="'devAdmin.done.hours' | transloco" [hint]="'devAdmin.done.hoursHint' | transloco" [error]="problem() === 'hours' ? ('devAdmin.done.hoursBad' | transloco) : ''">
          <input [id]="h.controlId" type="number" min="0.5" max="1000" step="0.5" [value]="draft().hours" (input)="patch({ hours: $any($event.target).value })" data-test="done-hours" />
        </ui-form-field>
        <ui-form-field #s [label]="'devAdmin.done.score' | transloco" [hint]="'devAdmin.done.scoreHint' | transloco" [error]="problem() === 'score' ? ('devAdmin.done.scoreBad' | transloco) : ''">
          <input [id]="s.controlId" type="number" min="0" max="100" [value]="draft().score" (input)="patch({ score: $any($event.target).value })" data-test="done-score" />
        </ui-form-field>
      </div>
      <ui-form-field #n [label]="'devAdmin.note' | transloco">
        <textarea [id]="n.controlId" rows="2" maxlength="1000" [value]="draft().note" (input)="patch({ note: $any($event.target).value })"></textarea>
      </ui-form-field>
    </div>
  `,
  styles: ADMIN_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CompletionFields {
  readonly draft = input.required<CompletionDraft>();
  readonly draftChange = output<CompletionDraft>();
  protected readonly today = kyivToday();
  protected readonly problem = computed(() => completionProblem(this.draft()));
  protected patch(p: Partial<CompletionDraft>): void { this.draftChange.emit({ ...this.draft(), ...p }); }
}
