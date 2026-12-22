import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { AssessmentResultDto } from 'api';
import { ASSESSMENT_STYLES, score } from './assessments-common';

/**
 * Результат оцінки 360: компетенції в рядках, групи оцінювачів у колонках, загальна оцінка без самооцінки. Групи, у яких замало відповідей, сервер не
 * віддає; екран пояснює це текстом і не показує кількості відповідей.
 */
@Component({
  selector: 'app-assessment-result',
  imports: [TranslocoPipe],
  template: `
    @if (result(); as r) {
      <p class="avg" data-test="as-average">{{ 'development.assessment.result.average' | transloco }}: <strong>{{ score(r.average) }}</strong> {{ 'development.assessment.result.of' | transloco: { max: r.scale.length } }}</p>
      @if (r.withheld) { <p class="notice" data-test="as-withheld">{{ 'development.assessment.result.withheld' | transloco }}</p> }
      @if (merged()) { <p class="notice" data-test="as-merged">{{ 'development.assessment.result.merged' | transloco }}</p> }
      @if (r.groups.length === 0) { <p class="mute" data-test="as-no-groups">{{ 'development.assessment.result.empty' | transloco }}</p> }
      @else {
        <table class="t" data-test="as-result">
          <caption class="ui-sr-only">{{ 'development.assessment.result.caption' | transloco }}</caption>
          <thead>
            <tr>
              <th scope="col">{{ 'development.assessment.result.competency' | transloco }}</th>
              @for (g of r.groups; track g.group) { <th scope="col" class="num">{{ 'development.assessment.group.' + g.group | transloco }}</th> }
              <th scope="col" class="num">{{ 'development.assessment.result.overall' | transloco }}</th>
            </tr>
          </thead>
          <tbody>
            @for (c of r.competencies; track c.id) {
              <tr>
                <td>{{ c.title }}@if (c.category) { <small>{{ c.category }}</small> }</td>
                @for (s of c.scores; track s.group) { <td class="num">{{ score(s.score) }}</td> }
                <td class="num"><strong>{{ score(c.overall) }}</strong>
                  <span class="track" aria-hidden="true"><span [style.width.%]="share(c.overall)"></span></span></td>
              </tr>
            }
          </tbody>
        </table>
      }
      <p class="mute">{{ 'development.assessment.result.scale' | transloco }}: {{ scale() }}</p>
    }
  `,
  styles: `${ASSESSMENT_STYLES}
    :host { display: flex; flex-direction: column; gap: 10px; }
    .avg { margin: 0; font-size: 14px; }
    .num { text-align: right !important; white-space: nowrap; }
    .track { display: block; height: 4px; margin-top: 4px; border-radius: 2px; background: var(--ui-bg-3); overflow: hidden; }
    .track span { display: block; height: 100%; background: var(--ui-acc); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssessmentResultView {
  readonly result = input.required<AssessmentResultDto>();
  protected readonly score = score;
  protected readonly merged = computed(() => this.result().groups.some((g) => g.group === 'colleagues'));
  protected readonly scale = computed(() => this.result().scale.map((s, i) => `${i + 1} — ${s}`).join('; '));

  protected share(v: number | string | null): number {
    return v === null ? 0 : (Number(v) / this.result().scale.length) * 100;
  }
}
