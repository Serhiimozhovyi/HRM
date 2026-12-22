import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, MyAssessmentFormDto, MyAssessmentResultDto, MyAssessmentTaskDto, MyAssessmentsDto } from 'api';
import { UiButton, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { AssessmentResultView } from './assessment-result';
import { ASSESSMENT_STYLES, statusOf } from './assessments-common';

/**
 * «Оцінювання» для кожного працівника: анкети, які просять заповнити, і власні результати, які відкрив HR. Перед анкетою сказано, анонімна вона чи іменна;
 * надіслану відповідь змінити не можна, тому є підтвердження.
 */
@Component({
  selector: 'app-my-assessments',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDrawer, UiEmptyState, UiFormField, UiStatusBadge, AssessmentResultView],
  template: `
    <ui-page-header [title]="'development.assessment.my.title' | transloco" [subtitle]="'development.assessment.my.subtitle' | transloco" />
    @if (off()) { <ui-empty-state icon="info" [title]="'development.assessment.off' | transloco" data-test="my-off" /> }
    @if (failed()) { <ui-empty-state icon="alert" [title]="'development.assessment.failed' | transloco" data-test="my-failed"><button uiButton type="button" (click)="load()">{{ 'development.assessment.retry' | transloco }}</button></ui-empty-state> }
    @if (mine(); as m) {
      @if (!m.linked) { <ui-empty-state icon="info" [title]="'development.assessment.my.unlinked' | transloco" [description]="'development.assessment.my.unlinkedText' | transloco" data-test="my-unlinked" /> }
      @else {
        <h2>{{ 'development.assessment.my.tasks' | transloco }}</h2>
        @if (m.tasks.length === 0) { <p class="mute" data-test="my-no-tasks">{{ 'development.assessment.my.noTasks' | transloco }}</p> }
        @else {
          <table class="t" data-test="my-tasks">
            <caption class="ui-sr-only">{{ 'development.assessment.my.tasks' | transloco }}</caption>
            <thead><tr><th scope="col">{{ 'development.assessment.person' | transloco }}</th><th scope="col">{{ 'development.assessment.my.as' | transloco }}</th>
              <th scope="col">{{ 'development.assessment.session' | transloco }}</th><th scope="col">{{ 'development.assessment.my.until' | transloco }}</th><th scope="col"><span class="ui-sr-only">{{ 'development.assessment.status' | transloco }}</span></th></tr></thead>
            <tbody>
              @for (x of m.tasks; track x.id) {
                <tr><td>{{ x.role === 'self' ? ('development.assessment.my.self' | transloco) : x.person.fullName }}<small>{{ x.role === 'self' ? '' : x.person.positionName }}</small></td>
                  <td>{{ 'development.assessment.my.role.' + x.role | transloco }}</td><td>{{ x.sessionTitle }}</td><td>{{ x.endsOn | kyivDate }}</td>
                  <td>@if (x.status === 'invited') { <button uiButton variant="primary" size="sm" type="button" (click)="open(x)" data-test="my-open">{{ 'development.assessment.my.fill' | transloco }}</button> }
                    @else { <ui-status-badge [tone]="x.status === 'submitted' ? 'ok' : 'neutral'">{{ 'development.assessment.rs.' + x.status | transloco }}</ui-status-badge> }</td></tr>
              }
            </tbody>
          </table>
        }
        <h2>{{ 'development.assessment.my.results' | transloco }}</h2>
        @if (m.results.length === 0) { <p class="mute" data-test="my-no-results">{{ 'development.assessment.my.noResults' | transloco }}</p> }
        <ul class="results">
          @for (r of m.results; track r.id) { <li><button type="button" class="linkbtn" (click)="show(r.id)" data-test="my-result">{{ r.sessionTitle }}</button> <span class="mute">{{ r.releasedAt | kyivDate }}</span></li> }
        </ul>
      }
    }

    @if (form(); as f) {
      <ui-drawer [title]="f.task.role === 'self' ? ('development.assessment.my.self' | transloco) : f.task.person.fullName" [subtitle]="f.task.sessionTitle" [width]="760" (closed)="form.set(null)">
        <p class="notice" data-test="my-privacy">{{ (f.task.role === 'self' ? 'development.assessment.my.privacy.self' : f.task.anonymous ? 'development.assessment.my.privacy.anonymous' : 'development.assessment.my.privacy.named') | transloco: { n: f.minGroup } }}</p>
        @for (c of f.competencies; track c.id) {
          <fieldset class="q" data-test="my-question">
            <legend>{{ c.title }}</legend>
            @if (c.description) { <p class="mute">{{ c.description }}</p> }
            @if (c.indicators.length) { <ul>@for (i of c.indicators; track $index) { <li>{{ i }}</li> }</ul> }
            <div class="opts">
              @for (s of f.scale; track $index; let i = $index) {
                <label><input type="radio" [name]="c.id" [checked]="scores().get(c.id) === i + 1" (change)="rate(c.id, i + 1)" /> <span><b>{{ i + 1 }}</b> {{ s }}</span></label>
              }
              <label><input type="radio" [name]="c.id" [checked]="scores().get(c.id) === null" (change)="rate(c.id, null)" data-test="my-skip" /> <span>{{ 'development.assessment.my.cannot' | transloco }}</span></label>
            </div>
          </fieldset>
        }
        <ui-form-field [label]="'development.assessment.comments.strengths' | transloco" [hint]="commentHint()" #fs><textarea [id]="fs.controlId" rows="3" maxlength="2000" [value]="strengths()" (input)="strengths.set($any($event.target).value)" data-test="my-strengths"></textarea></ui-form-field>
        <ui-form-field [label]="'development.assessment.comments.growth' | transloco" #fg><textarea [id]="fg.controlId" rows="3" maxlength="2000" [value]="growth()" (input)="growth.set($any($event.target).value)"></textarea></ui-form-field>
        <div uiDrawerActions class="actions">
          @switch (step()) {
            @case ('submit') {
              <span class="mute">{{ 'development.assessment.my.confirm' | transloco }}</span>
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit(f)" data-test="my-submit-yes">{{ 'development.assessment.my.submit' | transloco }}</button>
              <button uiButton type="button" (click)="step.set(null)">{{ 'development.assessment.no' | transloco }}</button>
            }
            @case ('decline') {
              <span class="mute">{{ 'development.assessment.my.declineConfirm' | transloco }}</span>
              <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="decline(f)" data-test="my-decline-yes">{{ 'development.assessment.my.decline' | transloco }}</button>
              <button uiButton type="button" (click)="step.set(null)">{{ 'development.assessment.no' | transloco }}</button>
            }
            @default {
              <button uiButton variant="primary" type="button" [disabled]="!ready()" (click)="step.set('submit')" data-test="my-submit">{{ 'development.assessment.my.submit' | transloco }}</button>
              @if (f.task.role !== 'self') { <button uiButton type="button" (click)="step.set('decline')" data-test="my-decline">{{ 'development.assessment.my.decline' | transloco }}</button> }
              @if (left() > 0) { <span class="mute" data-test="my-left">{{ 'development.assessment.my.left' | transloco: { n: left() } }}</span> }
              @else if (!ready()) { <span class="mute">{{ 'development.assessment.my.allSkipped' | transloco }}</span> }
            }
          }
        </div>
      </ui-drawer>
    }
    @if (result(); as r) {
      <ui-drawer [title]="r.sessionTitle" [subtitle]="r.releasedAt | kyivDate" [width]="760" (closed)="result.set(null)">
        <app-assessment-result [result]="r.result" />
        <h3>{{ 'development.assessment.conclusion.title' | transloco }}</h3>
        <p class="text" data-test="my-conclusion">{{ r.conclusion }}</p>
      </ui-drawer>
    }
  `,
  styles: `${ASSESSMENT_STYLES}
    h2 { font-size: 15px; font-weight: 600; margin: 16px 0 8px; }
    .results li { display: flex; gap: 8px; align-items: baseline; }
    .results { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; }
    .q { border: 0; border-top: 1px solid var(--ui-line); margin: 0; padding: 12px 0 0; font-size: 13px; } .q legend { font-weight: 600; font-size: 14px; padding: 0; float: left; width: 100%; }
    .q > * { clear: both; } .q ul { margin: 4px 0 8px; padding-left: 18px; color: var(--ui-ink-2); }
    .opts { display: flex; flex-direction: column; gap: 6px; margin-top: 8px; } .opts label { display: flex; gap: 8px; align-items: baseline; cursor: pointer; }
    .text { font-size: 13px; margin: 0; white-space: pre-line; overflow-wrap: anywhere; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyAssessments {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);
  protected readonly mine = signal<MyAssessmentsDto | null>(null);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly form = signal<MyAssessmentFormDto | null>(null);
  protected readonly result = signal<MyAssessmentResultDto | null>(null);
  /** Відповідь за компетенцією: рівень або null — «не можу оцінити»; немає ключа — ще не відповіли. */
  protected readonly scores = signal<ReadonlyMap<string, number | null>>(new Map());
  protected readonly strengths = signal('');
  protected readonly growth = signal('');
  protected readonly step = signal<'submit' | 'decline' | null>(null);
  protected readonly busy = signal(false);
  protected readonly left = computed(() => (this.form()?.competencies.length ?? 0) - this.scores().size);
  protected readonly ready = computed(() => this.left() === 0 && [...this.scores().values()].some((v) => v !== null));
  protected readonly commentHint = computed(() => (this.form()?.task.anonymous ? this.t.translate('development.assessment.my.commentHint') : ''));

  constructor() { this.load(); }

  protected load(): void {
    this.api.getMyAssessments().subscribe({
      next: (m) => { this.mine.set(m); this.failed.set(false); },
      error: (e: unknown) => { if (statusOf(e) === 404) this.off.set(true); else this.failed.set(true); },
    });
  }

  protected open(x: MyAssessmentTaskDto): void {
    this.api.getMyAssessmentForm({ taskId: x.id }).subscribe({
      next: (f) => { this.scores.set(new Map()); this.strengths.set(''); this.growth.set(''); this.step.set(null); this.form.set(f); },
      error: () => this.load(),
    });
  }

  protected rate(id: string, v: number | null): void { this.scores.update((m) => new Map(m).set(id, v)); }

  protected submit(f: MyAssessmentFormDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    const body = { taskId: f.task.id, scores: [...this.scores()].map(([competencyId, score]) => ({ competencyId, score })), strengths: this.strengths().trim() || null, growth: this.growth().trim() || null };
    this.api.submitMyAssessment({ body }).subscribe({
      next: () => this.finished('development.assessment.my.sent'),
      error: (e: unknown) => this.rejected(e),
    });
  }

  protected decline(f: MyAssessmentFormDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.declineMyAssessment({ body: { taskId: f.task.id } }).subscribe({ next: () => this.finished('development.assessment.my.declined'), error: (e: unknown) => this.rejected(e) });
  }

  private finished(key: string): void {
    this.busy.set(false);
    this.form.set(null);
    this.toast.success(this.t.translate(key));
    this.load();
  }

  /** Анкету вже закрито чи на неї відповіли — оновлюємо список; після збою (503) форма з відповідями лишається для повтору. */
  private rejected(e: unknown): void {
    this.busy.set(false);
    this.step.set(null);
    if ([404, 409].includes(statusOf(e))) { this.form.set(null); this.load(); }
  }

  protected show(id: string): void { this.api.getMyAssessmentResult({ id }).subscribe({ next: (r) => this.result.set(r) }); }
}
