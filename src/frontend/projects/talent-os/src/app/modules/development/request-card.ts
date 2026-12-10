import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningCourseBody, LearningRequestDto } from 'api';
import { UiButton, UiDialog, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { CoursePicker } from './course-picker';
import { DEV_STYLES, FORMATS, dateOrNull, errorTitle, quiet } from './development-common';

/**
 * Картка запиту HR на навчання (`/development/requests/:id`): дані запиту з посиланням на `/hr-requests/{id}`, «Призначити курс» (з каталогу або новий курс HRM
 * з назвою й провайдером із запиту) і «Повернути кадровику». Після призначення запит HR сам стає «Виконано» («передано в розвиток»).
 */
@Component({
  selector: 'app-learning-request-card',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDialog, UiEmptyState, UiFormField, UiStatusBadge, CoursePicker],
  template: `
    <ui-page-header [title]="(r()?.hrRequestNumber ?? '') + ' · ' + ('development.requests.card.title' | transloco)" [subtitle]="r()?.departmentName ?? ''">
      <a uiButton variant="ghost" routerLink="/development/requests" data-test="back">{{ 'development.requests.card.back' | transloco }}</a>
    </ui-page-header>
    @if (notFound()) {
      <ui-empty-state icon="info" [title]="'development.requests.card.notFound' | transloco" data-test="request-not-found" />
    } @else if (r(); as q) {
      <section class="card" data-test="request-card">
        <dl>
          <dt>{{ 'development.requests.columns.number' | transloco }}</dt>
          <dd><a [routerLink]="['/hr-requests', q.hrRequestId]" data-test="hr-request-link">{{ q.hrRequestNumber }}</a></dd>
          <dt>{{ 'development.requests.columns.person' | transloco }}</dt><dd data-test="request-person">{{ q.personName ?? '—' }}</dd>
          <dt>{{ 'development.requests.columns.program' | transloco }}</dt><dd data-test="request-program">{{ q.programTitle }}</dd>
          <dt>{{ 'development.requests.card.provider' | transloco }}</dt><dd>{{ q.provider ?? '—' }}</dd>
          <dt>{{ 'development.requests.columns.format' | transloco }}</dt><dd>{{ q.format ? ('development.format.' + q.format | transloco) : '—' }}</dd>
          <dt>{{ 'development.requests.card.dates' | transloco }}</dt>
          <dd class="ui-mono">{{ q.dateFrom ? (q.dateFrom | kyivDate) : '—' }} — {{ q.dateTo ? (q.dateTo | kyivDate) : '—' }}</dd>
          <dt>{{ 'development.requests.card.created' | transloco }}</dt><dd class="ui-mono">{{ q.createdOn | kyivDate }}</dd>
          <dt>{{ 'development.requests.columns.due' | transloco }}</dt>
          <dd class="ui-mono">{{ q.dueOn | kyivDate }} @if (q.overdue) { <ui-status-badge tone="bad">{{ 'development.requests.overdue' | transloco }}</ui-status-badge> }</dd>
          <dt>{{ 'development.filters.status' | transloco }}</dt>
          <dd><ui-status-badge [tone]="q.status === 'new' ? 'warn' : q.status === 'assigned' ? 'ok' : 'neutral'" data-test="request-status">{{ 'development.requests.status.' + q.status | transloco }}</ui-status-badge></dd>
        </dl>
        @if (q.status === 'new') {
          <div class="row">
            <button uiButton variant="primary" type="button" (click)="assigning.set(true)" data-test="request-assign">{{ 'development.requests.card.assign' | transloco }}</button>
            <button uiButton variant="secondary" type="button" (click)="returning.set(true)" data-test="request-return">{{ 'development.requests.card.return' | transloco }}</button>
          </div>
        }
      </section>

      @if (assigning()) {
        <ui-dialog [title]="'development.requests.assign.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="assigning.set(false)">
          <div class="modes" role="radiogroup" [attr.aria-label]="'development.requests.assign.title' | transloco">
            <label><input type="radio" name="mode" [checked]="mode() === 'catalog'" (change)="mode.set('catalog')" data-test="mode-catalog" /> {{ 'development.requests.assign.fromCatalog' | transloco }}</label>
            <label><input type="radio" name="mode" [checked]="mode() === 'new'" (change)="mode.set('new')" data-test="mode-new" /> {{ 'development.requests.assign.newCourse' | transloco }}</label>
          </div>
          @if (mode() === 'catalog') {
            <app-course-picker [label]="'development.assign.course' | transloco" [(courseId)]="courseId" [error]="errors()['course'] ?? ''" />
          } @else {
            <div class="form-grid">
              <ui-form-field #t class="wide" [label]="'development.catalog.fields.title' | transloco" [required]="true" [error]="errors()['title'] ?? ''">
                <input [id]="t.controlId" type="text" maxlength="300" [value]="title()" (input)="title.set($any($event.target).value)" data-test="new-title" />
              </ui-form-field>
              <ui-form-field #p [label]="'development.catalog.fields.provider' | transloco">
                <input [id]="p.controlId" type="text" maxlength="200" [value]="provider()" (input)="provider.set($any($event.target).value)" data-test="new-provider" />
              </ui-form-field>
              <ui-form-field #f [label]="'development.catalog.fields.format' | transloco">
                <select [id]="f.controlId" (change)="format.set($any($event.target).value)" data-test="new-format">
                  @for (o of formats; track o) { <option [value]="o" [selected]="o === format()">{{ 'development.format.' + o | transloco }}</option> }
                </select>
              </ui-form-field>
            </div>
          }
          <ui-form-field #d [label]="'development.assign.dueOn' | transloco" [hint]="'development.requests.assign.dueHint' | transloco" [error]="errors()['due'] ?? ''">
            <input [id]="d.controlId" type="date" [value]="dueOn()" (input)="dueOn.set($any($event.target).value)" data-test="assign-due-on" />
          </ui-form-field>
          <ng-container uiDialogActions>
            <button uiButton variant="ghost" type="button" (click)="assigning.set(false)" data-test="assign-cancel">{{ 'app.cancel' | transloco }}</button>
            <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="assign()" data-test="assign-confirm">{{ 'development.requests.assign.confirm' | transloco }}</button>
          </ng-container>
        </ui-dialog>
      }
      @if (returning()) {
        <ui-dialog [title]="'development.requests.return.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="returning.set(false)">
          <p>{{ 'development.requests.return.text' | transloco }}</p>
          <ng-container uiDialogActions>
            <button uiButton variant="ghost" type="button" (click)="returning.set(false)" data-test="return-cancel">{{ 'app.cancel' | transloco }}</button>
            <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="giveBack()" data-test="return-confirm">{{ 'development.requests.return.confirm' | transloco }}</button>
          </ng-container>
        </ui-dialog>
      }
    }
  `,
  styles: `${DEV_STYLES} .modes { display: flex; gap: 16px; font-size: 13px; } .card { max-width: 720px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LearningRequestCard implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  readonly id = input.required<string>();
  protected readonly formats = FORMATS;
  protected readonly r = signal<LearningRequestDto | null>(null);
  protected readonly notFound = signal(false);
  protected readonly assigning = signal(false);
  protected readonly returning = signal(false);
  protected readonly busy = signal(false);
  protected readonly mode = signal<'catalog' | 'new'>('catalog');
  protected readonly courseId = signal('');
  protected readonly title = signal('');
  protected readonly provider = signal('');
  protected readonly format = signal<string>('external');
  protected readonly dueOn = signal('');
  protected readonly errors = signal<Record<string, string>>({});
  protected readonly newCourse = computed<LearningCourseBody>(() => ({
    title: this.title().trim(), provider: this.provider().trim() || null, direction: 'other', format: this.format(), hours: null, url: null, description: null, defaultDueDays: null, version: null,
  }));

  ngOnInit(): void { this.load(); }

  private load(): void {
    this.api.getLearningRequest({ id: this.id() }, quiet()).subscribe({
      next: (q) => {
        this.r.set(q);
        this.title.set(q.programTitle);
        this.provider.set(q.provider ?? '');
        this.format.set(FORMATS.includes(q.format as (typeof FORMATS)[number]) ? q.format : 'external');
        this.dueOn.set(q.dateTo ?? '');
      },
      error: (e) => { if (e instanceof HttpErrorResponse && e.status === 404) this.notFound.set(true); },
    });
  }

  protected assign(): void {
    const req = this.i18n.translate('development.form.required');
    const e: Record<string, string> = {};
    if (this.mode() === 'catalog' && !this.courseId()) e['course'] = req;
    if (this.mode() === 'new' && !this.title().trim()) e['title'] = req;
    this.errors.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.api.assignLearningRequest({
      id: this.id(), body: { courseId: this.mode() === 'catalog' ? this.courseId() : null, newCourse: this.mode() === 'new' ? this.newCourse() : null, dueOn: dateOrNull(this.dueOn()) },
    }, quiet()).subscribe({
      next: (q) => { this.busy.set(false); this.r.set(q); this.assigning.set(false); this.toast.success(this.i18n.translate('development.requests.assign.done')); },
      error: (err) => { this.busy.set(false); this.toast.error(errorTitle(err) ?? this.i18n.translate('errors.generic')); },
    });
  }

  protected giveBack(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.returnLearningRequest({ id: this.id() }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('development.requests.return.done')); void this.router.navigateByUrl('/development/requests'); },
      error: () => this.busy.set(false),
    });
  }
}
