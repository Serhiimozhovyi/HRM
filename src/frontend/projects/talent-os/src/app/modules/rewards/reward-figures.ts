import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { RewardFiguresDto } from 'api';
import { num } from '../hr-control/control-common';
import { qty, uah } from '../payroll/payroll-common';

/** Складові винагороди за рік: те саме бачать C&B у перегляді й працівник на своїй сторінці. */
@Component({
  selector: 'app-reward-figures',
  imports: [TranslocoPipe],
  template: `
    <dl data-test="reward-figures">
      <div><dt>{{ 'rewards.figures.monthly' | transloco }}</dt><dd data-test="reward-monthly">{{ uah(figures().monthlySalary) }}</dd></div>
      <div><dt>{{ 'rewards.figures.total' | transloco }}<small>{{ 'rewards.figures.totalHint' | transloco: { n: num(figures().months) } }}</small></dt><dd data-test="reward-total">{{ uah(figures().salaryTotal) }}</dd></div>
      <div><dt>{{ 'rewards.figures.learning' | transloco }}</dt><dd data-test="reward-learning">
        @if (figures().courses === null) { <span class="mute">{{ 'rewards.figures.unknown' | transloco }}</span> }
        @else if (num(figures().courses) === 0) { {{ 'rewards.figures.noLearning' | transloco }} }
        @else { {{ 'rewards.figures.learningValue' | transloco: { courses: num(figures().courses), hours: hours() } }} }
      </dd></div>
      @for (p of figures().parts; track $index) {
        <div><dt>{{ p.name }}<small>{{ 'rewards.figures.part.' + p.article | transloco }}</small></dt><dd data-test="reward-part">{{ uah(p.amount) }}</dd></div>
      }
      @for (p of figures().missing; track p) {
        <div><dt>{{ 'rewards.figures.part.' + p | transloco }}</dt><dd class="mute" data-test="reward-missing">{{ 'rewards.figures.unknown' | transloco }}</dd></div>
      }
    </dl>
    <p class="mute">{{ 'rewards.figures.note' | transloco }}@if (figures().parts.length) { {{ 'rewards.figures.partsNote' | transloco }} }</p>
  `,
  styles: `
    dl { margin: 0; display: flex; flex-direction: column; }
    dl > div { display: flex; justify-content: space-between; gap: 16px; padding: 10px 0; border-bottom: 1px solid var(--ui-line); }
    dt small { display: block; color: var(--ui-mute); }
    dd { margin: 0; font-weight: 600; text-align: right; }
    .mute { color: var(--ui-mute); font-weight: 400; }
    p { font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RewardFigures {
  readonly figures = input.required<RewardFiguresDto>();
  protected readonly uah = uah;
  protected readonly num = num;
  protected readonly hours = computed(() => qty(num(this.figures().learningMinutes) / 60));
}
