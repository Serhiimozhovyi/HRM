import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, effect, inject, input, output, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningCourseDto, LearningTriggerRunDto, LearningTriggerEventDto } from 'api';
import { UiButton, UiFormField, UiToastService, UiDateInput } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { num } from '../manager/manager-common';

const quiet = () => new HttpContext().set(SILENT_ERRORS, true);
/** Відповіді не було або вона невідома (тайм-аут, мережа, 5xx): дія могла застосуватися — перед повтором звіряємо стан. */
const uncertain = (e: unknown) => !(e instanceof HttpErrorResponse) || e.status === 0 || e.status >= 500;

/**
 * «Призначити» запит на навчання (F-108/1): курс із каталогу і строк → `assignLearningRequest` саме для цього запиту.
 * Під час запиту кнопка заблокована; за відмови введене лишається; після успіху запит виходить з відкритих (черга перечитується).
 */
@Component({
  selector: 'app-learning-assign',
  imports: [UiDateInput, TranslocoPipe, UiButton, UiFormField],
  template: `
    <div class="act" data-test="learn-assign-panel">
      <ui-form-field #cf [label]="'development.work.course' | transloco" [required]="true">
        <select [id]="cf.controlId" [value]="courseId()" (change)="courseId.set($any($event.target).value)" data-test="learn-course">
          <option value="" disabled>{{ 'development.work.chooseCourse' | transloco }}</option>
          @for (c of courses(); track c.id) { <option [value]="c.id" [selected]="c.id === courseId()">{{ c.title }}@if (c.provider) { · {{ c.provider }} }</option> }
        </select>
      </ui-form-field>
      <ui-form-field #df [label]="'development.work.dueOn' | transloco">
        <ui-date-input [inputId]="df.controlId" [value]="dueOn()" (valueChange)="dueOn.set($event)" data-test="learn-due" />
      </ui-form-field>
      @if (confirming()) {
        <p class="q" data-test="learn-assign-confirm-text">{{ 'development.work.assign.confirm' | transloco }}</p>
        <div class="row">
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="assign()" data-test="learn-assign-confirm">{{ 'development.work.assign.button' | transloco }}</button>
          <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
        </div>
      } @else if (returning()) {
        <p class="q" data-test="learn-return-text">{{ 'devAdmin.request.returnText' | transloco }}</p>
        <div class="row">
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="giveBack()" data-test="learn-return-confirm">{{ 'devAdmin.request.return' | transloco }}</button>
          <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="returning.set(false)">{{ 'app.cancel' | transloco }}</button>
        </div>
      } @else {
        <div class="row">
          <button uiButton variant="primary" type="button" [disabled]="!courseId()" (click)="confirming.set(true)" data-test="learn-assign">{{ 'development.work.assign.button' | transloco }}</button>
          <button uiButton variant="ghost" type="button" (click)="returning.set(true)" data-test="learn-return">{{ 'devAdmin.request.return' | transloco }}</button>
        </div>
      }
    </div>
  `,
  styles: `.act { display: flex; flex-direction: column; gap: 10px; } .row { display: flex; gap: 8px; } .q { margin: 0; font-size: 13px; } select, input { font: inherit; width: 100%; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LearningAssignAction implements OnInit {
  readonly requestId = input.required<string>();
  readonly dueOnDefault = input<string | null>(null);
  readonly done = output<void>();
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly courses = signal<LearningCourseDto[]>([]);
  protected readonly courseId = signal('');
  protected readonly dueOn = signal('');
  protected readonly confirming = signal(false);
  protected readonly returning = signal(false);
  protected readonly busy = signal(false);

  constructor() {
    // Панель перейшла до іншого запиту: форма — з чистого аркуша.
    effect(() => { this.requestId(); const d = this.dueOnDefault(); untracked(() => { this.courseId.set(''); this.dueOn.set(d ?? ''); this.confirming.set(false); this.returning.set(false); }); });
  }

  ngOnInit(): void {
    this.api.listLearningCourses({ status: 'active', limit: 100 }, quiet()).subscribe({ next: (p) => this.courses.set(p.items), error: () => undefined });
  }

  protected assign(): void {
    if (this.busy() || !this.courseId()) return;
    this.busy.set(true);
    this.api.assignLearningRequest({ id: this.requestId(), body: { courseId: this.courseId(), dueOn: this.dueOn() || null, newCourse: null } }).subscribe({
      next: () => { this.busy.set(false); this.confirming.set(false); this.toast.success(this.i18n.translate('development.work.assign.done')); this.done.emit(); },
      error: () => this.busy.set(false),
    });
  }

  /** Навчання організувати не можна: запит знову в кадровика, з черги розвитку він зникає. */
  protected giveBack(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.returnLearningRequest({ id: this.requestId() }).subscribe({
      next: () => { this.busy.set(false); this.returning.set(false); this.toast.success(this.i18n.translate('devAdmin.request.returned')); this.done.emit(); },
      error: () => this.busy.set(false),
    });
  }
}

/**
 * Рішення щодо пакета автопризначень (F-108/2): склад показаного пакета, «Підтвердити» чи «Пропустити» з його ID та версією.
 * Якщо відповідь невідома (тайм-аут, збій), повтор спершу перечитує пакет: уже вирішений — показуємо серверний стан без другого запиту.
 */
@Component({
  selector: 'app-learning-run',
  imports: [TranslocoPipe, UiButton],
  template: `
    <div class="act" data-test="learn-run">
      <dl>
        <dt>{{ 'development.work.run.hires' | transloco }}</dt><dd class="ui-mono">{{ num(run().hires) }}</dd>
        <dt>{{ 'development.work.run.transfers' | transloco }}</dt><dd class="ui-mono">{{ num(run().transfers) }}</dd>
        <dt>{{ 'development.work.run.managers' | transloco }}</dt><dd class="ui-mono">{{ num(run().managers) }}</dd>
        <dt>{{ 'development.work.run.rules' | transloco }}</dt><dd class="ui-mono">{{ num(run().activeRules) }}</dd>
      </dl>
      @if (events().length) {
        <ul class="ev" data-test="learn-run-events">
          @for (e of events(); track $index) { <li>{{ e.person.name }} <span class="ui-mute">{{ e.position.name }} · {{ 'development.work.run.trigger.' + e.trigger | transloco }}</span></li> }
        </ul>
      }
      @if (decided()) {
        <p class="ui-mute" data-test="learn-run-decided">{{ 'development.work.run.decided' | transloco }}</p>
      } @else if (choice(); as c) {
        <p class="q" data-test="learn-run-question">{{ (c === 'confirm' ? 'development.work.confirmRun.confirm' : 'devAdmin.run.discardText') | transloco }}</p>
        <div class="row">
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="decide()" [attr.data-test]="'learn-run-' + c">{{ (c === 'confirm' ? 'development.work.confirmRun.button' : 'devAdmin.run.discard') | transloco }}</button>
          <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="choice.set(null)">{{ 'app.cancel' | transloco }}</button>
        </div>
      } @else {
        <div class="row">
          <button uiButton variant="primary" type="button" (click)="choice.set('confirm')" data-test="learn-run-start">{{ 'development.work.confirmRun.button' | transloco }}</button>
          <button uiButton variant="ghost" type="button" (click)="choice.set('discard')" data-test="learn-run-discard-start">{{ 'devAdmin.run.discard' | transloco }}</button>
        </div>
      }
      @if (failed(); as f) { <p class="err" role="alert" data-test="learn-run-error">{{ (f === 'confirm' ? 'development.work.run.error' : 'devAdmin.run.discardError') | transloco }}</p> }
    </div>
  `,
  styles: `.act { display: flex; flex-direction: column; gap: 10px; font-size: 13px; } .row { display: flex; gap: 8px; } .q { margin: 0; }
    dl { display: grid; grid-template-columns: 200px auto; gap: 4px 12px; margin: 0; } dt { color: var(--ui-mute); } dd { margin: 0; }
    .ev { list-style: none; margin: 0; padding: 0; max-height: 200px; overflow: auto; } .ev li { padding: 3px 0; border-bottom: 1px solid var(--ui-line); }
    .err { margin: 0; color: var(--ui-bad); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LearningRunAction {
  readonly run = input.required<LearningTriggerRunDto>();
  readonly done = output<void>();
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly num = num;
  protected readonly events = signal<LearningTriggerEventDto[]>([]);
  /** Яке рішення просять підтвердити: застосувати переведення й керівників чи пропустити їх. */
  protected readonly choice = signal<'confirm' | 'discard' | null>(null);
  protected readonly busy = signal(false);
  protected readonly failed = signal<'confirm' | 'discard' | null>(null);
  protected readonly decided = signal(false);
  /** Попередня спроба завершилась без відомої відповіді. */
  private unsure = false;

  constructor() {
    effect(() => {
      const id = this.run().id;
      untracked(() => {
        this.choice.set(null); this.failed.set(null); this.decided.set(false); this.unsure = false; this.events.set([]);
        this.api.listLearningTriggerRunEvents({ id }, quiet()).subscribe({ next: (p) => { if (this.run().id === id) this.events.set(p.items); }, error: () => undefined });
      });
    });
  }

  protected decide(): void {
    const choice = this.choice();
    if (this.busy() || !choice) return;
    this.busy.set(true);
    this.failed.set(null);
    if (!this.unsure) { this.send(choice); return; }
    // Повтор після невідомої відповіді: спершу актуальний стан пакета.
    this.api.listLearningTriggerRuns({}, quiet()).subscribe({
      next: (p) => {
        const now = p.items.find((r) => r.id === this.run().id);
        if (!now || !now.awaitingDecision) { this.busy.set(false); this.decided.set(true); this.done.emit(); return; }
        this.send(choice, now.version);
      },
      error: () => { this.busy.set(false); this.failed.set(choice); },
    });
  }

  private send(choice: 'confirm' | 'discard', version: number | string = this.run().version): void {
    const p = { id: this.run().id, body: { version } };
    (choice === 'confirm' ? this.api.confirmLearningTriggerRun(p, quiet()) : this.api.discardLearningTriggerRun(p, quiet())).subscribe({
      next: () => { this.busy.set(false); this.unsure = false; this.toast.success(this.i18n.translate(choice === 'confirm' ? 'development.work.confirmRun.done' : 'devAdmin.run.discarded')); this.done.emit(); },
      error: (e: unknown) => {
        this.busy.set(false);
        this.failed.set(choice);
        // 409 (уже вирішено / інша версія) або невідома відповідь — наступна спроба звіряє стан.
        this.unsure = uncertain(e) || (e instanceof HttpErrorResponse && e.status === 409);
      },
    });
  }
}

/**
 * «Зберегти оцінку» ІПР (F-108/3): коментар і дата наступного перегляду → `reviewDevelopmentPlan` з версією плану.
 * Після успіху черга й картка перечитуються з сервера.
 */
@Component({
  selector: 'app-learning-review',
  imports: [UiDateInput, TranslocoPipe, UiButton, UiFormField],
  template: `
    <div class="act" data-test="learn-review">
      <ui-form-field #cm [label]="'development.work.reviewComment' | transloco" [required]="true">
        <textarea [id]="cm.controlId" rows="3" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="learn-review-comment"></textarea>
      </ui-form-field>
      <ui-form-field #nr [label]="'development.work.nextReviewOn' | transloco">
        <ui-date-input [inputId]="nr.controlId" [value]="nextReviewOn()" (valueChange)="nextReviewOn.set($event)" data-test="learn-review-next" />
      </ui-form-field>
      @if (confirming()) {
        <p class="q">{{ 'development.work.reviewPlan.confirm' | transloco }}</p>
        <div class="row">
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="save()" data-test="learn-review-confirm">{{ 'development.work.reviewPlan.button' | transloco }}</button>
          <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="confirming.set(false)">{{ 'app.cancel' | transloco }}</button>
        </div>
      } @else {
        <button uiButton variant="primary" type="button" [disabled]="!comment().trim()" (click)="confirming.set(true)" data-test="learn-review-save">{{ 'development.work.reviewPlan.button' | transloco }}</button>
      }
    </div>
  `,
  styles: `.act { display: flex; flex-direction: column; gap: 10px; } .row { display: flex; gap: 8px; } .q { margin: 0; font-size: 13px; } textarea, input { font: inherit; width: 100%; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LearningReviewAction {
  readonly planId = input.required<string>();
  readonly version = input.required<number | string>();
  readonly done = output<void>();
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly comment = signal('');
  protected readonly nextReviewOn = signal('');
  protected readonly confirming = signal(false);
  protected readonly busy = signal(false);

  constructor() {
    effect(() => { this.planId(); untracked(() => { this.comment.set(''); this.nextReviewOn.set(''); this.confirming.set(false); }); });
  }

  protected save(): void {
    if (this.busy() || !this.comment().trim()) return;
    this.busy.set(true);
    this.api.reviewDevelopmentPlan({ id: this.planId(), body: { comment: this.comment().trim(), nextReviewOn: this.nextReviewOn() || null, version: this.version() } }).subscribe({
      next: () => { this.busy.set(false); this.confirming.set(false); this.toast.success(this.i18n.translate('development.work.reviewPlan.done')); this.done.emit(); },
      error: () => this.busy.set(false),
    });
  }
}
