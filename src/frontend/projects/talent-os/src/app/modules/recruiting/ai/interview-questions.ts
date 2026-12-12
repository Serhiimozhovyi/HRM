import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NgTemplateOutlet } from '@angular/common';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AiTasksService, CriterionItem, InterviewQuestionsDto, QuestionDecisionItem, QuestionItem, RecruitingService } from 'api';
import { UiAiBadge, UiButton, UiIcon, UiToastService } from 'ui';
import { AI_TYPES, AiAvailability } from '../../../core/ai/ai-availability.service';
import { AiTaskStatus } from '../../../core/ai/ai-task-status';
import { AiTaskWatcher, isActiveStatus } from '../../../core/ai/ai-task-watcher';
import { AuthService } from '../../../core/auth/auth.service';
import { PERMISSIONS } from '../../../core/permissions';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';

type Decision = 'accepted' | 'edited' | 'rejected';
export const QUESTION_TYPES = ['behavioral', 'technical', 'situational'] as const;

/** Пункт робочого набору; `from` — ключ пункту пропозиції AI, з якого він узятий (для журналу рішень). */
interface DraftQuestion extends Required<QuestionItem> { from?: string; }
interface DraftCriterion extends Required<CriterionItem> { from?: string; }

const sameQuestion = (a: QuestionItem, b: QuestionItem) =>
  a.competency === b.competency && a.question === b.question && a.type === b.type && a.listenFor === b.listenFor;
const sameCriterion = (a: CriterionItem, b: CriterionItem) => a.key === b.key && a.name === b.name && a.description === b.description;
const q = (x: Partial<QuestionItem>): DraftQuestion => ({ competency: x.competency ?? '', question: x.question ?? '', type: x.type ?? 'behavioral', listenFor: x.listenFor ?? '' });
const c = (x: Partial<CriterionItem>): DraftCriterion => ({ key: x.key ?? '', name: x.name ?? '', description: x.description ?? '' });

/**
 * Питання до інтерв'ю: набір вакансії (без `applicationId`) або заявки (з урахуванням профілю кандидата).
 * Ручне редагування працює без AI; пропозиція AI — окремий блок, пункти якого рекрутер приймає, виправляє чи відхиляє.
 * Критерії збереженого набору стають рядками форми оцінки інтерв'юера.
 */
@Component({
  selector: 'app-interview-questions',
  imports: [NgTemplateOutlet, TranslocoPipe, UiButton, UiIcon, UiAiBadge, AiTaskStatus],
  template: `
    <section class="card" data-test="questions">
      <header>
        <h2>{{ 'ai.questions.title' | transloco }}</h2>
        @if (data()?.set; as s) {
          @if (s.source === 'ai' || s.source === 'ai_edited') { <ui-ai-badge [tooltip]="'ai.questions.sourceAi' | transloco: { model: s.model || '—' }" /> }
        }
      </header>

      @if (failed() === 'unavailable') {
        <p class="ui-mute" data-test="q-unavailable">{{ 'ai.questions.unavailable' | transloco }}</p>
      } @else if (failed() === 'error') {
        <div class="row" role="alert" data-test="q-error">
          <span class="ui-mute">{{ 'ai.questions.loadError' | transloco }}</span>
          <button uiButton size="sm" type="button" (click)="retry()" data-test="q-retry">{{ 'peek.retry' | transloco }}</button>
        </div>
      } @else if (!data()) {
        <div class="skel" aria-hidden="true" data-test="q-loading"><span></span><span></span></div>
      } @else {
      @if (canStart()) {
        <div class="row">
          <button uiButton type="button" class="ai-btn" [disabled]="starting() || active()" (click)="start()" data-test="generate-questions">
            <ui-icon name="sparkles" [size]="14" /> {{ 'ai.questions.generate' | transloco }}
          </button>
        </div>
      } @else if (notApproved()) {
        <p class="ui-mute" data-test="ai-not-approved">{{ 'ai.notApproved' | transloco }}</p>
      }
      @if (data()?.task; as t) {
        @if (t.status) {
          <app-ai-task-status [status]="t.status" [errorCode]="t.errorCode" [model]="t.model" [finishedAt]="t.finishedAt"
                              [canCancel]="canCancel" [canRetry]="canStart()" (cancelTask)="cancelTask()" (retryTask)="start()" />
        }
      }

      @if (suggestionOpen()) {
        <div class="sug" data-test="suggestion">
          <h3><ui-icon name="sparkles" [size]="14" /> {{ 'ai.questions.suggestion' | transloco }}</h3>
          @for (x of data()!.suggestion!.questions ?? []; track $index) {
            <div class="s-item" [class.done]="decisionOf('question', 'q' + ($index + 1))" data-test="s-question">
              <div><strong>{{ x.competency }}</strong> <span class="ui-mute">{{ 'ai.questions.type.' + x.type | transloco }}</span></div>
              <p>{{ x.question }}</p>
              @if (x.listenFor) { <p class="ui-mute">{{ 'ai.questions.listenFor' | transloco }}: {{ x.listenFor }}</p> }
              @if (canWrite) { <ng-container *ngTemplateOutlet="acts; context: { kind: 'question', key: 'q' + ($index + 1), item: x }" /> }
            </div>
          }
          @for (x of data()!.suggestion!.criteria ?? []; track x.key) {
            <div class="s-item" [class.done]="decisionOf('criterion', x.key!)" data-test="s-criterion">
              <div><strong>{{ x.name }}</strong> <span class="ui-mono ui-mute">{{ x.key }}</span></div>
              <p>{{ x.description }}</p>
              @if (canWrite) { <ng-container *ngTemplateOutlet="acts; context: { kind: 'criterion', key: x.key, item: x }" /> }
            </div>
          }
        </div>
      }

      <h3>{{ 'ai.questions.set' | transloco }}</h3>
      @for (x of questions(); track $index) {
        <div class="q" data-test="question">
          @if (canWrite) {
            <div class="grid">
              <input [value]="x.competency" (input)="patchQ($index, { competency: val($event) })" [attr.aria-label]="'ai.questions.competency' | transloco" [placeholder]="'ai.questions.competency' | transloco" data-test="q-competency" />
              <select [value]="x.type" (change)="patchQ($index, { type: val($event) })" [attr.aria-label]="'ai.questions.typeLabel' | transloco">
                @for (t of types; track t) { <option [value]="t" [selected]="t === x.type">{{ 'ai.questions.type.' + t | transloco }}</option> }
              </select>
              <button uiButton size="sm" variant="ghost" type="button" (click)="removeQ($index)" [attr.aria-label]="'ai.questions.remove' | transloco" data-test="q-remove"><ui-icon name="trash" [size]="14" /></button>
            </div>
            <textarea rows="2" [value]="x.question" (input)="patchQ($index, { question: val($event) })" [placeholder]="'ai.questions.question' | transloco" data-test="q-text"></textarea>
            <input [value]="x.listenFor" (input)="patchQ($index, { listenFor: val($event) })" [placeholder]="'ai.questions.listenFor' | transloco" />
          } @else {
            <div><strong>{{ x.competency }}</strong> <span class="ui-mute">{{ 'ai.questions.type.' + x.type | transloco }}</span></div>
            <p>{{ x.question }}</p>
            @if (x.listenFor) { <p class="ui-mute">{{ 'ai.questions.listenFor' | transloco }}: {{ x.listenFor }}</p> }
          }
        </div>
      } @empty { <p class="ui-mute" data-test="q-empty">{{ 'ai.questions.empty' | transloco }}</p> }
      @if (canWrite) { <button uiButton size="sm" type="button" (click)="addQ()" data-test="q-add"><ui-icon name="plus" [size]="14" /> {{ 'ai.questions.add' | transloco }}</button> }

      <h3>{{ 'ai.questions.criteria' | transloco }}</h3>
      @for (x of criteria(); track $index) {
        <div class="q" data-test="criterion">
          @if (canWrite) {
            <div class="grid c">
              <input [value]="x.key" (input)="patchC($index, { key: val($event) })" [placeholder]="'ai.questions.key' | transloco" class="ui-mono" data-test="c-key" />
              <input [value]="x.name" (input)="patchC($index, { name: val($event) })" [placeholder]="'ai.questions.name' | transloco" data-test="c-name" />
              <button uiButton size="sm" variant="ghost" type="button" (click)="removeC($index)" [attr.aria-label]="'ai.questions.remove' | transloco"><ui-icon name="trash" [size]="14" /></button>
            </div>
            <input [value]="x.description" (input)="patchC($index, { description: val($event) })" [placeholder]="'ai.questions.description' | transloco" />
          } @else {
            <div><strong>{{ x.name }}</strong> <span class="ui-mono ui-mute">{{ x.key }}</span></div><p>{{ x.description }}</p>
          }
        </div>
      } @empty { <p class="ui-mute">{{ 'ai.questions.noCriteria' | transloco }}</p> }
      @if (canWrite) {
        <div class="row">
          <button uiButton size="sm" type="button" (click)="addC()" data-test="c-add"><ui-icon name="plus" [size]="14" /> {{ 'ai.questions.addCriterion' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="busy() || !valid()" (click)="save()" data-test="q-save">{{ 'app.save' | transloco }}</button>
        </div>
        @if (!valid()) { <p class="invalid" data-test="q-invalid">{{ 'ai.questions.invalid' | transloco }}</p> }
      }
      }
    </section>

    <ng-template #acts let-kind="kind" let-key="key" let-item="item">
      <div class="row">
        <button uiButton size="sm" type="button" [variant]="decisionOf(kind, key) === 'accepted' ? 'primary' : 'secondary'" (click)="decide(kind, key, item, 'accepted')" data-test="s-accept">{{ 'ai.resume.accept' | transloco }}</button>
        <button uiButton size="sm" type="button" [variant]="decisionOf(kind, key) === 'edited' ? 'primary' : 'secondary'" (click)="decide(kind, key, item, 'edited')" data-test="s-edit">{{ 'ai.resume.edit' | transloco }}</button>
        <button uiButton size="sm" type="button" [variant]="decisionOf(kind, key) === 'rejected' ? 'danger' : 'ghost'" (click)="decide(kind, key, item, 'rejected')" data-test="s-reject">{{ 'ai.resume.reject' | transloco }}</button>
      </div>
    </ng-template>
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    header { display: flex; align-items: center; gap: 10px; } h2 { font-size: 14px; font-weight: 600; }
    h3 { font-size: 12px; font-weight: 600; color: var(--ui-mute); margin: 8px 0 0; display: flex; align-items: center; gap: 6px; }
    .invalid { margin: 0; color: var(--ui-bad); }
    .row { display: flex; gap: 8px; align-items: center; } .ai-btn { color: var(--ui-ai); border-color: var(--ui-ai-3); }
    .sug { background: var(--ui-ai-2); border: 1px solid var(--ui-ai-3); border-radius: var(--ui-r); padding: 10px 12px; display: flex; flex-direction: column; gap: 8px; }
    .s-item .ui-mute, .q .ui-mute { margin-left: 8px; }
    .sug h3 { color: var(--ui-ai); margin: 0; } .s-item { background: var(--ui-bg); border-radius: var(--ui-r); padding: 8px 10px; } .s-item.done { opacity: .75; } .s-item p { margin: 2px 0; }
    .q { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 10px; display: flex; flex-direction: column; gap: 6px; } .q p { margin: 0; }
    .grid { display: grid; grid-template-columns: 1fr 160px auto; gap: 8px; } .grid.c { grid-template-columns: 200px 1fr auto; }
    input, select, textarea { font: inherit; width: 100%; }
    .skel { display: flex; flex-direction: column; gap: 8px; } .skel span { height: 40px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class InterviewQuestions implements OnInit {
  readonly vacancyId = input.required<string>();
  /** Із заявкою — набір заявки (питання з урахуванням профілю кандидата); без — набір вакансії. */
  readonly applicationId = input<string | null>(null);
  /** Набір збережено: форма оцінки бере критерії нового набору. */
  readonly saved = output<CriterionItem[]>();

  private readonly recruiting = inject(RecruitingService);
  private readonly aiTasks = inject(AiTasksService);
  private readonly ai = inject(AiAvailability);
  private readonly watcher = inject(AiTaskWatcher);
  private readonly destroyRef = inject(DestroyRef);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly auth = inject(AuthService);

  protected readonly types = QUESTION_TYPES;
  protected readonly canWrite = this.auth.hasPermission(PERMISSIONS.interviewQuestionsWrite);
  protected readonly canCancel = this.auth.hasPermission(PERMISSIONS.aiTaskView);
  private readonly canRequest = this.auth.hasPermission(PERMISSIONS.aiRequest);
  private readonly subject = computed(() => (this.applicationId() ? 'application' : 'vacancy'));
  protected readonly canStart = computed(() => this.canRequest && this.ai.isAvailable(AI_TYPES.interviewQuestions, this.subject()));
  protected readonly notApproved = computed(() => this.canRequest && this.ai.status(AI_TYPES.interviewQuestions, this.subject()) === 'not_approved');

  protected readonly data = signal<InterviewQuestionsDto | null>(null);
  protected readonly questions = signal<DraftQuestion[]>([]);
  protected readonly criteria = signal<DraftCriterion[]>([]);
  protected readonly decisions = signal<Record<string, Decision>>({});
  protected readonly starting = signal(false);
  protected readonly busy = signal(false);
  protected readonly active = computed(() => isActiveStatus(this.data()?.task.status));
  /** unavailable — 403/404 (немає доступу або найм вибув): нічого з попереднього набору не показуємо; error — інший збій, можна повторити. */
  protected readonly failed = signal<'unavailable' | 'error' | null>(null);
  private dirty = false;
  /** Відповідь для попереднього найму (панель уже перейшла далі) ігнорується. */
  private seq = 0;

  constructor() {
    // Панель найму перемикається J/K без перестворення компонента: новий найм — чистий стан і нове читання.
    effect(() => { this.vacancyId(); this.applicationId(); untracked(() => this.reset()); });
  }

  /** Те саме, що перевіряє бекенд: компетенція й текст питання; ключ критерію латиницею (до 50 символів) і назва. */
  protected readonly valid = computed(() =>
    this.questions().every((x) => x.competency.trim() !== '' && x.question.trim() !== '')
    && this.criteria().every((x) => /^[A-Za-z0-9_-]{1,50}$/.test(x.key) && x.name.trim() !== '')
    && new Set(this.criteria().map((x) => x.key)).size === this.criteria().length);

  /** Пропозицію показуємо, поки її не збережено в набір (aiTaskId набору ≠ задачі). */
  protected readonly suggestionOpen = computed(() => {
    const d = this.data();
    return !!d?.suggestion && d.task.status === 'completed' && d.set?.aiTaskId !== d.task.taskId && this.aiEnabled();
  });
  private readonly aiEnabled = computed(() => this.ai.status(AI_TYPES.interviewQuestions, this.subject()) !== 'disabled');

  ngOnInit(): void {
    this.watcher
      .watch((e) => e.type === 'recruiting.interview-questions' && e.subjectId === (this.applicationId() ?? this.vacancyId()), () => this.active())
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => this.load());
  }

  protected val(e: Event): string { return (e.target as HTMLInputElement).value; }
  protected decisionOf(kind: string, key: string): Decision | undefined { return this.decisions()[`${kind}:${key}`]; }

  private reset(): void {
    this.data.set(null);
    this.questions.set([]);
    this.criteria.set([]);
    this.decisions.set({});
    this.dirty = false;
    this.load();
  }

  protected retry(): void { this.load(); }

  private load(): void {
    const mine = ++this.seq;
    this.failed.set(null);
    this.recruiting.getInterviewQuestions({ id: this.vacancyId(), applicationId: this.applicationId() ?? undefined },
      new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (d) => {
        if (mine !== this.seq) return;
        this.data.set(d);
        if (!this.dirty) { this.questions.set((d.set?.questions ?? []).map(q)); this.criteria.set((d.set?.criteria ?? []).map(c)); }
      },
      error: (e: HttpErrorResponse) => {
        if (mine !== this.seq) return;
        this.data.set(null);
        this.questions.set([]);
        this.criteria.set([]);
        this.failed.set(e.status === 403 || e.status === 404 ? 'unavailable' : 'error');
      },
    });
  }

  protected start(): void {
    if (this.starting()) return;
    this.starting.set(true);
    this.recruiting.startInterviewQuestions({ id: this.vacancyId(), body: { applicationId: this.applicationId() } }).subscribe({
      next: () => { this.starting.set(false); this.decisions.set({}); this.load(); },
      // 404/409/422: повідомлення показав interceptor; оновлюємо доступність
      error: () => { this.starting.set(false); void this.ai.refresh(); },
    });
  }

  protected cancelTask(): void {
    const id = this.data()?.task.taskId;
    if (id) this.aiTasks.cancelAiTask({ id }).subscribe(() => this.load());
  }

  // ---- ручне редагування ----
  protected addQ(): void { this.dirty = true; this.questions.update((l) => [...l, q({})]); }
  protected removeQ(i: number): void { this.dirty = true; this.questions.update((l) => l.filter((_, j) => j !== i)); }
  protected patchQ(i: number, p: Partial<QuestionItem>): void { this.dirty = true; this.questions.update((l) => l.map((x, j) => (j === i ? { ...x, ...p } : x))); }
  protected addC(): void { this.dirty = true; this.criteria.update((l) => [...l, c({})]); }
  protected removeC(i: number): void { this.dirty = true; this.criteria.update((l) => l.filter((_, j) => j !== i)); }
  protected patchC(i: number, p: Partial<CriterionItem>): void { this.dirty = true; this.criteria.update((l) => l.map((x, j) => (j === i ? { ...x, ...p } : x))); }

  // ---- рішення по пропозиції ----
  /** Прийняти / виправити — пункт потрапляє в робочий набір (виправляється там же); відхилити — прибирає його звідти. */
  protected decide(kind: 'question' | 'criterion', key: string, item: QuestionItem & CriterionItem, decision: Decision): void {
    this.dirty = true;
    const id = `${kind}:${key}`;
    this.decisions.update((d) => ({ ...d, [id]: decision }));
    if (kind === 'question') this.questions.update((l) => l.filter((x) => x.from !== key));
    else this.criteria.update((l) => l.filter((x) => x.from !== key));
    if (decision === 'rejected') return;
    if (kind === 'question') this.questions.update((l) => [...l, { ...q(item), from: key }]);
    else this.criteria.update((l) => [...l, { ...c(item), from: key }]);
  }

  protected save(): void {
    if (this.busy()) return;
    const d = this.data();
    const sug = d?.suggestion;
    const taskId = d?.task.taskId ?? null;
    const decisions: QuestionDecisionItem[] = [];
    if (sug && taskId && this.suggestionOpen()) {
      for (const [id, decision] of Object.entries(this.decisions())) {
        const [kind, ...rest] = id.split(':');
        const key = rest.join(':');
        let final: Decision = decision;
        if (decision === 'accepted') {
          // прийнято, але потім виправлено в наборі — це «виправлено»
          const src = kind === 'question' ? sug.questions?.[Number(key.slice(1)) - 1] : sug.criteria?.find((x) => x.key === key);
          const now = kind === 'question' ? this.questions().find((x) => x.from === key) : this.criteria().find((x) => x.from === key);
          if (src && now && !(kind === 'question' ? sameQuestion(src as QuestionItem, now as QuestionItem) : sameCriterion(src as CriterionItem, now as CriterionItem))) final = 'edited';
        }
        decisions.push({ kind, key, decision: final });
      }
    }
    this.busy.set(true);
    const at = this.seq;
    const strip = <T extends { from?: string }>(x: T): Omit<T, 'from'> => { const copy = { ...x }; delete copy.from; return copy; };
    this.recruiting.putInterviewQuestions({
      id: this.vacancyId(), applicationId: this.applicationId() ?? undefined,
      body: {
        questions: this.questions().map(strip), criteria: this.criteria().map(strip),
        aiTaskId: decisions.length ? taskId : null, decisions: decisions.length ? decisions : null,
      },
    }).subscribe({
      next: (set) => {
        this.busy.set(false);
        this.toast.success(this.i18n.translate('ai.questions.saved'));
        // Панель уже перейшла до іншого найму: його набір не чіпаємо.
        if (at !== this.seq) return;
        this.dirty = false;
        this.decisions.set({});
        this.saved.emit(set.criteria);
        this.load();
      },
      error: () => this.busy.set(false),
    });
  }
}
