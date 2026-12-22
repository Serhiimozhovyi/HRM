import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { AssessmentTeamCardDto, AssessmentTeamRowDto, DevelopmentService } from 'api';
import { UiButton, UiDrawer, UiEmptyState, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { AssessmentResultView } from './assessment-result';
import { ASSESSMENT_STYLES, score, statusOf } from './assessments-common';

/** Результати завершених сесій для керівника: оцінки за групами й висновок HR, без коментарів і переліку оцінювачів. */
@Component({
  selector: 'app-assessment-team',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDrawer, UiEmptyState, AssessmentResultView],
  template: `
    <ui-page-header [title]="'development.assessment.team.title' | transloco" [subtitle]="'development.assessment.team.subtitle' | transloco" />
    @if (off()) { <ui-empty-state icon="info" [title]="'development.assessment.off' | transloco" data-test="tm-off" /> }
    @else if (failed()) { <ui-empty-state icon="alert" [title]="'development.assessment.failed' | transloco" data-test="tm-failed"><button uiButton type="button" (click)="fetch(null)">{{ 'development.assessment.retry' | transloco }}</button></ui-empty-state> }
    @else if (loaded() && items().length === 0) { <ui-empty-state icon="users" [title]="'development.assessment.team.empty' | transloco" [description]="'development.assessment.team.emptyText' | transloco" data-test="tm-empty" /> }
    @if (items().length) {
      <table class="t" data-test="tm-list">
        <caption class="ui-sr-only">{{ 'development.assessment.team.title' | transloco }}</caption>
        <thead><tr><th scope="col">{{ 'development.assessment.person' | transloco }}</th><th scope="col">{{ 'development.assessment.session' | transloco }}</th>
          <th scope="col">{{ 'development.assessment.closedOn' | transloco }}</th><th scope="col">{{ 'development.assessment.result.average' | transloco }}</th></tr></thead>
        <tbody>
          @for (x of items(); track x.id) {
            <tr><td><button type="button" class="linkbtn" (click)="open(x.id)" data-test="tm-open">{{ x.person.fullName }}</button><small>{{ x.person.positionName }} · {{ x.person.departmentName }}</small></td>
              <td>{{ x.sessionTitle }}</td><td>{{ x.closedAt | kyivDate }}</td><td>{{ score(x.average) }} {{ 'development.assessment.result.of' | transloco: { max: x.levels } }}</td></tr>
          }
        </tbody>
      </table>
      @if (cursor()) { <div class="actions more"><button uiButton type="button" (click)="fetch(cursor())" data-test="tm-more">{{ 'development.assessment.more' | transloco }}</button></div> }
    }
    @if (card(); as c) {
      <ui-drawer [title]="c.person.fullName" [subtitle]="c.sessionTitle" [width]="760" (closed)="card.set(null)">
        <app-assessment-result [result]="c.result" />
        <h3>{{ 'development.assessment.conclusion.title' | transloco }}</h3>
        <p class="text" data-test="tm-conclusion">{{ c.conclusion ?? ('development.assessment.team.noConclusion' | transloco) }}</p>
        <p class="notice" data-test="tm-released">{{ (c.released ? 'development.assessment.team.released' : 'development.assessment.team.notReleased') | transloco }}</p>
      </ui-drawer>
    }
  `,
  styles: `${ASSESSMENT_STYLES} .more { margin-top: 12px; } .text { font-size: 13px; margin: 0; white-space: pre-line; overflow-wrap: anywhere; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssessmentTeamPage {
  private readonly api = inject(DevelopmentService);
  protected readonly score = score;
  protected readonly items = signal<AssessmentTeamRowDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly card = signal<AssessmentTeamCardDto | null>(null);

  constructor() { this.fetch(null); }

  protected fetch(cursor: string | null): void {
    this.api.listTeamAssessments({ cursor: cursor ?? undefined }).subscribe({
      next: (p) => { this.items.set(cursor ? [...this.items(), ...p.items] : p.items); this.cursor.set(p.nextCursor); this.failed.set(false); this.loaded.set(true); },
      error: (e: unknown) => { if (statusOf(e) === 404) this.off.set(true); else this.failed.set(true); },
    });
  }

  protected open(id: string): void { this.api.getTeamAssessment({ id }).subscribe({ next: (c) => this.card.set(c) }); }
}
