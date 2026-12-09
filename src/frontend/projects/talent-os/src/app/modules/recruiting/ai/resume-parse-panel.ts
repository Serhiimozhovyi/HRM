import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe } from '@jsverse/transloco';
import { AiTasksService, CandidateDto, ItemDecisionDto, RecruitingService, ResumeParseDto } from 'api';
import { UiAiBadge, UiButton, UiIcon } from 'ui';
import { AiTaskStatus } from '../../../core/ai/ai-task-status';
import { AiTaskWatcher, isActiveStatus } from '../../../core/ai/ai-task-watcher';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { CONTACT_KEYS, PROFILE_KEYS, ResumeKey, currentValue, fromText, isEmptyValue, sameValue, suggestedValue, toText } from './resume-format';

type Decision = 'accepted' | 'edited' | 'rejected';
interface Row { key: ResumeKey; group: 'contact' | 'profile'; current: string; suggested: string; confidence: number | null; conflict: boolean; }

/**
 * Пропозиція розбору резюме: поле → поточне → запропоноване → «прийняти / виправити / відхилити».
 * AI лише пропонує; запис у кандидата робить рекрутер кнопкою «Застосувати», рішення по кожному полю — у журнал.
 */
@Component({
  selector: 'app-resume-parse-panel',
  imports: [TranslocoPipe, UiButton, UiIcon, UiAiBadge, AiTaskStatus, KyivDatePipe],
  template: `
    <section class="card" data-test="resume-panel">
      <header>
        <h2><ui-icon name="sparkles" [size]="16" /> {{ 'ai.resume.title' | transloco }}</h2>
        <ui-ai-badge />
      </header>
      @if (data(); as d) {
        <app-ai-task-status [status]="d.task.status" [errorCode]="d.task.errorCode" [model]="d.task.model" [finishedAt]="d.task.finishedAt"
                            [canCancel]="canCancel" [canRetry]="canRequest" (cancelTask)="cancelTask()" (retryTask)="retry.emit()" />
        @if (d.suggestion; as s) {
          @if (decided()) {
            <p class="ui-mute" data-test="resume-decided">{{ 'ai.resume.decided' | transloco }}</p>
            <ul class="decisions">
              @for (r of d.decisions; track r.key) {
                <li>{{ 'ai.resume.fields.' + r.key | transloco }}: <strong>{{ 'ai.decision.' + r.decision | transloco }}</strong>
                  <span class="ui-mono ui-mute stamp">{{ r.at | kyivDate: true }}</span></li>
              }
            </ul>
          } @else {
            <p class="ui-mute">{{ 'ai.resume.intro' | transloco }}</p>
            @for (w of s.warnings ?? []; track $index) { <p class="warn" data-test="resume-warning">{{ w }}</p> }
            <table>
              <thead>
                <tr>
                  <th>{{ 'ai.resume.field' | transloco }}</th><th>{{ 'ai.resume.current' | transloco }}</th>
                  <th>{{ 'ai.resume.suggested' | transloco }}</th><th>{{ 'ai.resume.decision' | transloco }}</th>
                </tr>
              </thead>
              <tbody>
                @for (r of rows(); track r.key) {
                  <tr [attr.data-key]="r.key" [class.conflict]="r.conflict">
                    <th scope="row">{{ 'ai.resume.fields.' + r.key | transloco }}</th>
                    <td class="val" data-test="current">@if (r.current) { {{ r.current }} } @else { <span class="ui-mute">—</span> }</td>
                    <td class="val ai" data-test="suggested">
                      @if (choice(r.key)?.decision === 'edited') {
                        <textarea rows="3" [value]="choice(r.key)!.text" (input)="setText(r.key, $any($event.target).value)"
                                  [attr.aria-label]="'ai.resume.editField' | transloco" data-test="edit-input"></textarea>
                      } @else { {{ r.suggested }} }
                      @if (r.confidence !== null) { <span class="conf ui-mono ui-mute">{{ 'ai.resume.confidence' | transloco }} {{ r.confidence }}</span> }
                    </td>
                    <td class="acts">
                      @if (canWrite) {
                        <button uiButton size="sm" type="button" [variant]="choice(r.key)?.decision === 'accepted' ? 'primary' : 'secondary'"
                                [attr.aria-pressed]="choice(r.key)?.decision === 'accepted'" (click)="decide(r.key, 'accepted')" data-test="accept">
                          {{ 'ai.resume.accept' | transloco }}</button>
                        <button uiButton size="sm" type="button" [variant]="choice(r.key)?.decision === 'edited' ? 'primary' : 'secondary'"
                                [attr.aria-pressed]="choice(r.key)?.decision === 'edited'" (click)="decide(r.key, 'edited')" data-test="edit">
                          {{ 'ai.resume.edit' | transloco }}</button>
                        <button uiButton size="sm" type="button" [variant]="choice(r.key)?.decision === 'rejected' ? 'danger' : 'ghost'"
                                [attr.aria-pressed]="choice(r.key)?.decision === 'rejected'" (click)="decide(r.key, 'rejected')" data-test="reject">
                          {{ 'ai.resume.reject' | transloco }}</button>
                      }
                    </td>
                  </tr>
                } @empty { <tr><td colspan="4" class="ui-mute">{{ 'ai.resume.nothing' | transloco }}</td></tr> }
              </tbody>
            </table>
            @if (canWrite) {
              <div class="foot">
                <button uiButton type="button" (click)="acceptNoConflicts()" data-test="accept-all">{{ 'ai.resume.acceptAll' | transloco }}</button>
                <button uiButton variant="primary" type="button" [disabled]="decidedCount() === 0 || busy()" (click)="apply()" data-test="apply">
                  {{ 'ai.resume.apply' | transloco }}
                </button>
                <span class="ui-mute">{{ 'ai.resume.undecidedHint' | transloco: { count: rows().length - decidedCount() } }}</span>
              </div>
            }
          }
        }
      }
    </section>
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-ai-3); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    header { display: flex; align-items: center; gap: 10px; }
    h2 { font-size: 14px; font-weight: 600; display: flex; align-items: center; gap: 6px; color: var(--ui-ai); }
    table { width: 100%; border-collapse: collapse; }
    th, td { text-align: left; vertical-align: top; padding: 8px; border-bottom: 1px solid var(--ui-line); }
    thead th { font-size: 11px; color: var(--ui-mute); font-weight: 500; }
    tbody th { width: 140px; font-weight: 500; }
    .val { white-space: pre-line; overflow-wrap: anywhere; }
    .ai { background: var(--ui-ai-2); }
    tr.conflict .ai { box-shadow: inset 3px 0 0 var(--ui-warn); }
    .conf { display: block; font-size: 11px; }
    textarea { width: 100%; font: inherit; }
    .acts { white-space: nowrap; display: flex; gap: 4px; }
    .foot { display: flex; gap: 10px; align-items: center; }
    .warn { color: var(--ui-warn); margin: 0; }
    .decisions { margin: 0; padding-left: 18px; } .stamp { margin-left: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ResumeParsePanel implements OnInit {
  readonly candidateId = input.required<string>();
  readonly taskId = input.required<string>();
  readonly applied = output<CandidateDto>();
  readonly retry = output<void>();

  private readonly recruiting = inject(RecruitingService);
  private readonly aiTasks = inject(AiTasksService);
  private readonly watcher = inject(AiTaskWatcher);
  private readonly destroyRef = inject(DestroyRef);
  private readonly auth = inject(AuthService);

  protected readonly canWrite = this.auth.hasPermission(PERMISSIONS.candidateWrite);
  protected readonly canCancel = this.auth.hasPermission(PERMISSIONS.aiTaskView);
  protected readonly canRequest = this.auth.hasPermission(PERMISSIONS.aiRequest);
  protected readonly data = signal<ResumeParseDto | null>(null);
  protected readonly busy = signal(false);
  private readonly choices = signal<Partial<Record<ResumeKey, { decision: Decision; text: string }>>>({});

  protected readonly decided = computed(() => (this.data()?.decisions.length ?? 0) > 0);
  protected readonly decidedCount = computed(() => this.rows().filter((r) => this.choices()[r.key]).length);

  /** Рядки лише з непорожньою пропозицією; решта полів AI не запропонував. */
  protected readonly rows = computed<Row[]>(() => {
    const d = this.data();
    const s = d?.suggestion;
    if (!d || !s) return [];
    const conf = (s.confidence ?? {}) as Record<string, number | string>;
    return [...CONTACT_KEYS, ...PROFILE_KEYS].flatMap((key): Row[] => {
      const sug = suggestedValue(key, s);
      if (isEmptyValue(sug)) return [];
      const cur = currentValue(key, d.current);
      const c = conf[key];
      return [{
        key, group: CONTACT_KEYS.includes(key) ? 'contact' : 'profile',
        current: toText(key, cur), suggested: toText(key, sug), confidence: c === undefined ? null : Number(c),
        conflict: !isEmptyValue(cur) && !sameValue(key, cur, sug),
      }];
    });
  });

  constructor() {
    effect(() => { this.taskId(); untracked(() => { this.choices.set({}); this.load(); }); });
  }

  ngOnInit(): void {
    this.watcher
      .watch((e) => e.subjectId === this.candidateId() && e.type === 'recruiting.resume-parse', () => isActiveStatus(this.data()?.task.status ?? 'queued'))
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => this.load());
  }

  protected choice(key: ResumeKey) { return this.choices()[key]; }

  protected load(): void {
    this.recruiting.getResumeParse({ id: this.candidateId(), taskId: this.taskId() }).subscribe((d) => this.data.set(d));
  }

  protected cancelTask(): void {
    this.aiTasks.cancelAiTask({ id: this.taskId() }).subscribe(() => this.load());
  }

  protected decide(key: ResumeKey, decision: Decision): void {
    const row = this.rows().find((r) => r.key === key);
    this.choices.update((c) => ({ ...c, [key]: { decision, text: decision === 'edited' ? (c[key]?.text || row?.suggested || '') : (c[key]?.text ?? '') } }));
  }

  protected setText(key: ResumeKey, text: string): void {
    this.choices.update((c) => (c[key] ? { ...c, [key]: { ...c[key]!, text } } : c));
  }

  /** «Прийняти все без конфліктів»: лише поля, де поточне значення порожнє або збігається. */
  protected acceptNoConflicts(): void {
    this.choices.update((c) => {
      const next = { ...c };
      for (const r of this.rows()) if (!r.conflict && !next[r.key]) next[r.key] = { decision: 'accepted', text: '' };
      return next;
    });
  }

  protected apply(): void {
    if (this.busy() || this.decidedCount() === 0) return;
    const items = this.rows().map((r): { group: Row['group']; item: ItemDecisionDto } => {
      const c = this.choices()[r.key];
      const decision: Decision = c?.decision ?? 'rejected'; // без рішення = відхилено
      const item: ItemDecisionDto = { key: r.key, decision };
      if (decision === 'edited') item.value = fromText(r.key, c!.text);
      return { group: r.group, item };
    });
    this.busy.set(true);
    this.recruiting.applyResumeParse({
      id: this.candidateId(), taskId: this.taskId(),
      body: {
        fields: items.filter((i) => i.group === 'contact').map((i) => i.item),
        profile: items.filter((i) => i.group === 'profile').map((i) => i.item),
      },
    }).subscribe({
      next: (c) => { this.busy.set(false); this.load(); this.applied.emit(c); },
      error: () => this.busy.set(false), // 409 дублікат тощо: toast від interceptor, вибір лишається
    });
  }
}
