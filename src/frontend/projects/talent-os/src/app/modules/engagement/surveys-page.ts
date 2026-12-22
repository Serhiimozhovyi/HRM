import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { EngagementDepartmentDto, EngagementService, EnpsSurveyDto } from 'api';
import { UiBadgeTone, UiButton, UiDateInput, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { addDays, signed } from '../manager/manager-common';
import { FORM_STYLES, MANAGER_STYLES, isOff, kyivToday, problemText, quiet } from './engagement-common';

/** Чернетка опитування: назва, кого питаємо, останній день. */
@Component({
  selector: 'app-survey-form',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput],
  template: `
    <ui-drawer [title]="(survey() ? 'engagement.surveys.edit' : 'engagement.surveys.create') | transloco" [width]="520" (closed)="closed.emit()">
      <form id="survey-form" class="form" (submit)="$event.preventDefault(); save()">
        <ui-form-field #t [label]="'engagement.surveys.name' | transloco" [required]="true" [hint]="'engagement.surveys.nameHint' | transloco" [error]="submitted() && !title().trim() ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" maxlength="200" [value]="title()" (input)="title.set($any($event.target).value)" data-test="survey-title" />
        </ui-form-field>
        <ui-form-field #d [label]="'engagement.surveys.who' | transloco">
          <select [id]="d.controlId" (change)="department.set($any($event.target).value)" data-test="survey-department">
            <option value="">{{ 'engagement.surveys.company' | transloco }}</option>
            @for (x of departments(); track x.id) { <option [value]="x.id" [selected]="x.id === department()">{{ x.name }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #e [label]="'engagement.surveys.endsOn' | transloco" [required]="true" [error]="submitted() && !endsOn() ? ('app.required' | transloco) : ''">
          <ui-date-input [inputId]="e.controlId" [value]="endsOn()" (valueChange)="endsOn.set($event)" data-test="survey-ends" />
        </ui-form-field>
        @if (error()) { <p class="error" role="alert" data-test="survey-form-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="survey-form" [disabled]="busy()" data-test="survey-save">{{ 'engagement.surveys.saveDraft' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: FORM_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SurveyForm implements OnInit {
  readonly survey = input<EnpsSurveyDto | null>(null);
  readonly departments = input.required<readonly EngagementDepartmentDto[]>();
  readonly closed = output<void>();
  readonly saved = output<void>();
  private readonly api = inject(EngagementService);
  private readonly i18n = inject(TranslocoService);
  protected readonly title = signal('');
  protected readonly department = signal('');
  protected readonly endsOn = signal(addDays(kyivToday(), 14));
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  ngOnInit(): void {
    const s = this.survey();
    if (s) { this.title.set(s.title); this.department.set(s.departmentId ?? ''); this.endsOn.set(s.endsOn); }
  }

  protected save(): void {
    this.submitted.set(true);
    if (this.busy() || !this.title().trim() || !this.endsOn()) return;
    const body = { title: this.title().trim(), departmentId: this.department() || null, endsOn: this.endsOn() };
    const s = this.survey();
    this.busy.set(true);
    this.error.set('');
    (s ? this.api.updateEnpsSurvey({ id: s.id, body }, quiet()) : this.api.createEnpsSurvey({ body }, quiet())).subscribe({
      next: () => this.saved.emit(),
      error: (e: unknown) => { this.busy.set(false); this.error.set(problemText(this.i18n, e)); },
    });
  }
}

const TONES: Readonly<Record<string, UiBadgeTone>> = { draft: 'neutral', active: 'accent', closed: 'ok' };
type Ask = { action: 'launch' | 'close' | 'delete'; survey: EnpsSurveyDto };

/** «Опитування eNPS» (HR): чернетка, запуск, завершення, коментарі без авторів. Хто відповів, не видно й тут. */
@Component({
  selector: 'app-surveys-page',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, UiStatusBadge, UiDialog, UiDrawer, SurveyForm],
  template: `
    <ui-page-header [title]="'engagement.surveys.title' | transloco" [subtitle]="'engagement.surveys.subtitle' | transloco">
      @if (!off()) { <button uiButton variant="primary" type="button" (click)="form.set({ survey: null })" data-test="survey-add">{{ 'engagement.surveys.create' | transloco }}</button> }
    </ui-page-header>
    @if (off()) { <ui-empty-state icon="info" [title]="'engagement.off' | transloco" data-test="surveys-off" /> }
    @else if (failed()) { <ui-empty-state icon="alert" [title]="'engagement.failed' | transloco"><button uiButton type="button" (click)="load()">{{ 'engagement.retry' | transloco }}</button></ui-empty-state> }
    @else if (items(); as list) {
      @if (list.length) {
        <table class="t" data-test="surveys">
          <thead><tr>@for (h of ['name', 'who', 'status', 'endsOn', 'answered', 'score']; track h) { <th scope="col">{{ 'engagement.surveys.col.' + h | transloco }}</th> }<th><span class="ui-sr-only">{{ 'engagement.surveys.actions' | transloco }}</span></th></tr></thead>
          <tbody>
            @for (s of list; track s.id) {
              <tr data-test="survey-row">
                <td>@if (s.status === 'draft') { <button class="linkbtn title" type="button" (click)="form.set({ survey: s })">{{ s.title }}</button> } @else { {{ s.title }} }</td>
                <td>{{ s.departmentName ?? ('engagement.surveys.company' | transloco) }}</td>
                <td><ui-status-badge [tone]="tones[s.status]">{{ 'engagement.surveys.st.' + s.status | transloco }}</ui-status-badge></td>
                <td>{{ (s.status === 'closed' ? s.closedAt : s.endsOn) | kyivDate }}</td>
                <td>@if (s.status !== 'draft') { {{ s.answered === null ? ('engagement.surveys.few' | transloco: { of: s.invited }) : ('engagement.enps.of' | transloco: { n: s.answered, of: s.invited }) }}
                  @if (s.status === 'active' && +s.reachable < +s.invited) { <span class="mute small sub">{{ 'engagement.surveys.reachable' | transloco: { n: s.reachable } }}</span> } }</td>
                <td>{{ s.status !== 'closed' ? '' : s.score === null ? ('engagement.hidden' | transloco) : num(s.score) }}</td>
                <td><div class="row end">
                  @if (s.status === 'draft') {
                    <button uiButton size="sm" type="button" (click)="ask.set({ action: 'launch', survey: s })" data-test="survey-launch">{{ 'engagement.surveys.launch' | transloco }}</button>
                    <button uiButton size="sm" variant="ghost" type="button" (click)="ask.set({ action: 'delete', survey: s })">{{ 'engagement.delete' | transloco }}</button>
                  }
                  @if (s.status === 'active') { <button uiButton size="sm" type="button" (click)="ask.set({ action: 'close', survey: s })" data-test="survey-close">{{ 'engagement.surveys.close' | transloco }}</button> }
                  @if (s.hasComments) { <button uiButton size="sm" variant="ghost" type="button" (click)="openComments(s)" data-test="survey-comments">{{ 'engagement.surveys.comments' | transloco }}</button> }
                </div></td>
              </tr>
            }
          </tbody>
        </table>
        <p class="mute small">{{ 'engagement.surveys.resultsHint' | transloco }}</p>
      } @else { <ui-empty-state icon="info" [title]="'engagement.surveys.empty' | transloco" [description]="'engagement.surveys.emptyText' | transloco" data-test="surveys-empty" /> }
    } @else { <p class="mute" role="status">{{ 'app.loading' | transloco }}</p> }

    @if (form(); as f) { <app-survey-form [survey]="f.survey" [departments]="departments()" (closed)="form.set(null)" (saved)="form.set(null); load()" /> }
    @if (ask(); as a) {
      <ui-dialog [title]="'engagement.surveys.ask.' + a.action | transloco: { title: a.survey.title }" (closed)="ask.set(null)">
        <p>{{ 'engagement.surveys.askText.' + a.action | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="ask.set(null)">{{ 'app.back' | transloco }}</button>
        <button uiDialogActions uiButton [variant]="a.action === 'launch' ? 'primary' : 'danger'" type="button" [disabled]="busy()" (click)="run(a)" data-test="survey-yes">{{ 'engagement.surveys.yes.' + a.action | transloco }}</button>
      </ui-dialog>
    }
    @if (comments(); as c) {
      <ui-drawer [title]="'engagement.surveys.commentsOf' | transloco: { title: c.title }" (closed)="comments.set(null)">
        <p class="mute small">{{ 'engagement.surveys.commentsHint' | transloco }}</p>
        <ul class="quotes" data-test="comments">@for (x of c.items; track $index) { <li>{{ x }}</li> }</ul>
      </ui-drawer>
    }
  `,
  styles: `${MANAGER_STYLES} .title { font-size: 13px; text-align: left; } .end { justify-content: flex-end; } .sub { display: block; } .quotes { list-style: none; padding: 0; margin: 0; font-size: 13px; } .quotes li { padding: 10px 0; border-top: 1px solid var(--ui-line); white-space: pre-wrap; overflow-wrap: anywhere; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SurveysPage {
  private readonly api = inject(EngagementService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly items = signal<EnpsSurveyDto[] | null>(null);
  protected readonly departments = signal<EngagementDepartmentDto[]>([]);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly form = signal<{ survey: EnpsSurveyDto | null } | null>(null);
  protected readonly ask = signal<Ask | null>(null);
  protected readonly comments = signal<{ title: string; items: string[] } | null>(null);
  protected readonly tones = TONES;
  protected readonly num = signed;

  constructor() {
    this.api.listEnpsDepartments({}, quiet()).subscribe({ next: (d) => this.departments.set(d), error: () => undefined });
    this.load();
  }

  protected load(): void {
    this.failed.set(false);
    this.api.listEnpsSurveys({}, quiet()).subscribe({ next: (l) => this.items.set(l), error: (e: unknown) => { this.off.set(isOff(e)); this.failed.set(!isOff(e)); } });
  }

  protected run(a: Ask): void {
    if (this.busy()) return;
    this.busy.set(true);
    const p = { id: a.survey.id };
    const done = { next: () => { this.finish(); this.toast.success(this.i18n.translate(`engagement.surveys.did.${a.action}`)); this.load(); }, error: (e: unknown) => { this.finish(); this.toast.error(problemText(this.i18n, e)); this.load(); } };
    if (a.action === 'delete') this.api.deleteEnpsSurvey(p, quiet()).subscribe(done);
    else (a.action === 'launch' ? this.api.launchEnpsSurvey(p, quiet()) : this.api.closeEnpsSurvey(p, quiet())).subscribe(done);
  }

  private finish(): void { this.busy.set(false); this.ask.set(null); }

  protected openComments(s: EnpsSurveyDto): void {
    this.api.listEnpsComments({ id: s.id }, quiet()).subscribe({ next: (items) => this.comments.set({ title: s.title, items }), error: (e: unknown) => this.toast.error(problemText(this.i18n, e)) });
  }
}
