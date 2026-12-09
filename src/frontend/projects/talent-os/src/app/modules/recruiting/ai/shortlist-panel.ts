import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { AiTasksService, RecruitingService, ShortlistDto, ShortlistRankDto, StageDto } from 'api';
import { UiAiBadge, UiButton, UiIcon, UiStatusBadge } from 'ui';
import { AI_TYPES, AiAvailability } from '../../../core/ai/ai-availability.service';
import { AiTaskStatus } from '../../../core/ai/ai-task-status';
import { AiTaskWatcher, isActiveStatus } from '../../../core/ai/ai-task-watcher';
import { AuthService } from '../../../core/auth/auth.service';
import { PERMISSIONS } from '../../../core/permissions';

const FIT_TONE = { strong: 'ok', partial: 'warn', weak: 'bad' } as const;

/**
 * «AI short list»: рейтинг кандидатів вакансії (бал, відповідність, сильні сторони, прогалини, пояснення).
 * Рекрутер сам вирішує: «До short list» або «Не погоджуюсь». Кнопки «Відхилити кандидата» чи переміщення етапом тут немає.
 */
@Component({
  selector: 'app-shortlist-panel',
  imports: [RouterLink, TranslocoPipe, UiButton, UiIcon, UiAiBadge, UiStatusBadge, AiTaskStatus],
  template: `
    <section class="card" data-test="shortlist-panel">
      <header>
        <h2><ui-icon name="sparkles" [size]="16" /> {{ 'ai.shortlist.title' | transloco }}</h2>
        <ui-ai-badge />
      </header>
      @if (canStart()) {
        <fieldset class="stages" [disabled]="active()">
          <legend>{{ 'ai.shortlist.stages' | transloco }}</legend>
          @for (s of selectable(); track s.code) {
            <label><input type="checkbox" [checked]="chosen().has(s.code)" (change)="toggleStage(s.code)" [attr.data-test]="'stage-' + s.code" /> {{ s.name }}</label>
          }
        </fieldset>
        <div class="row">
          <button uiButton variant="primary" type="button" [disabled]="starting() || active() || chosen().size === 0" (click)="start()" data-test="start-shortlist">
            <ui-icon name="sparkles" [size]="14" /> {{ 'ai.shortlist.start' | transloco }}
          </button>
          <span class="ui-mute">{{ 'ai.shortlist.hintProfiles' | transloco }}</span>
        </div>
      } @else if (notApproved()) {
        <p class="ui-mute" data-test="ai-not-approved">{{ 'ai.notApproved' | transloco }}</p>
      }

      @if (data(); as d) {
        @if (d.task.status) {
          <app-ai-task-status [status]="d.task.status" [errorCode]="d.task.errorCode" [model]="d.task.model" [finishedAt]="d.task.finishedAt"
                              [canCancel]="canCancel" [canRetry]="canStart()" (cancelTask)="cancelTask()" (retryTask)="start()" />
        }
        @if (d.task.status === 'completed') {
          @if (d.criteria.length) {
            <p class="ui-mute" data-test="criteria">{{ 'ai.shortlist.criteria' | transloco }}: {{ d.criteria.join('; ') }}</p>
          }
          <ol class="ranking">
            @for (r of d.ranking; track r.applicationId) {
              <li class="item" [attr.data-test]="'rank'" [attr.data-application]="r.applicationId">
                <div class="head">
                  <a class="nm" [routerLink]="['/recruiting/applications', r.applicationId]">{{ r.candidateName }}</a>
                  <span class="score ui-mono" data-test="score">{{ r.score }}</span>
                  <ui-status-badge [tone]="fitTone(r)">{{ 'ai.fit.' + r.fit | transloco }}</ui-status-badge>
                  @if (r.shortlisted) { <ui-status-badge tone="ai"><ui-icon name="star" [size]="12" /> {{ 'ai.shortlist.inList' | transloco }}</ui-status-badge> }
                  @if (r.decision === 'rejected') { <ui-status-badge tone="neutral">{{ 'ai.shortlist.disagreed' | transloco }}</ui-status-badge> }
                </div>
                <div class="bar" aria-hidden="true"><span [style.width.%]="r.score"></span></div>
                <div class="cols">
                  <div><h3>{{ 'ai.shortlist.strengths' | transloco }}</h3><ul>@for (x of r.strengths; track $index) { <li>{{ x }}</li> }</ul></div>
                  <div><h3>{{ 'ai.shortlist.gaps' | transloco }}</h3><ul>@for (x of r.gaps; track $index) { <li>{{ x }}</li> }</ul></div>
                </div>
                <p class="expl" data-test="explanation">{{ r.explanation }}</p>
                @if (canDecide) {
                  <div class="row">
                    <button uiButton size="sm" variant="primary" type="button" [disabled]="busy() || r.shortlisted" (click)="decide(r, 'accepted')" data-test="to-shortlist">
                      <ui-icon name="star" [size]="14" /> {{ 'ai.shortlist.accept' | transloco }}
                    </button>
                    <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy() || r.decision === 'rejected'" (click)="decide(r, 'rejected')" data-test="disagree">
                      {{ 'ai.shortlist.reject' | transloco }}
                    </button>
                  </div>
                }
              </li>
            } @empty { <p class="ui-mute">{{ 'ai.shortlist.empty' | transloco }}</p> }
          </ol>
        }
      }
    </section>
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-ai-3); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    header { display: flex; align-items: center; gap: 10px; }
    h2 { font-size: 14px; font-weight: 600; display: flex; align-items: center; gap: 6px; color: var(--ui-ai); }
    h3 { font-size: 11px; font-weight: 600; color: var(--ui-mute); margin: 0 0 2px; }
    .stages { border: 0; padding: 0; margin: 0; display: flex; gap: 14px; flex-wrap: wrap; align-items: center; }
    .stages legend { float: left; margin-right: 12px; color: var(--ui-mute); font-size: 12px; }
    .row { display: flex; gap: 8px; align-items: center; }
    .ranking { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 10px; }
    .item { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 10px 12px; display: flex; flex-direction: column; gap: 8px; }
    .head { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
    .nm { font-weight: 600; color: var(--ui-ink); } .score { font-size: 18px; color: var(--ui-ai); font-weight: 600; }
    .bar { height: 4px; background: var(--ui-ai-2); border-radius: 2px; } .bar span { display: block; height: 100%; background: var(--ui-ai); border-radius: 2px; }
    .cols { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; } ul { margin: 0; padding-left: 18px; }
    .expl { margin: 0; white-space: pre-line; color: var(--ui-ink-2); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ShortlistPanel implements OnInit {
  readonly vacancyId = input.required<string>();
  readonly stages = input<StageDto[]>([]);
  /** Рішення рекрутера змінили позначки short list: дошка перечитується. */
  readonly changed = output<void>();

  private readonly recruiting = inject(RecruitingService);
  private readonly aiTasks = inject(AiTasksService);
  private readonly ai = inject(AiAvailability);
  private readonly watcher = inject(AiTaskWatcher);
  private readonly destroyRef = inject(DestroyRef);
  private readonly auth = inject(AuthService);

  protected readonly canDecide = this.auth.hasPermission(PERMISSIONS.shortlistWrite);
  protected readonly canCancel = this.auth.hasPermission(PERMISSIONS.aiTaskView);
  private readonly canRequest = this.auth.hasPermission(PERMISSIONS.aiRequest);
  protected readonly canStart = computed(() => this.canRequest && this.ai.isAvailable(AI_TYPES.shortlist, 'vacancy'));
  protected readonly notApproved = computed(() => this.canRequest && this.ai.status(AI_TYPES.shortlist, 'vacancy') === 'not_approved');
  protected readonly data = signal<ShortlistDto | null>(null);
  protected readonly starting = signal(false);
  protected readonly busy = signal(false);
  protected readonly chosen = signal<Set<string>>(new Set());
  protected readonly active = computed(() => isActiveStatus(this.data()?.task.status));
  protected readonly selectable = computed(() => this.stages().filter((s) => !s.isTerminal));

  constructor() {
    // за замовчуванням усі активні етапи (етапи приходять від батька асинхронно)
    effect(() => {
      const codes = this.selectable().map((s) => s.code);
      untracked(() => { if (this.chosen().size === 0 && codes.length > 0) this.chosen.set(new Set(codes)); });
    });
  }

  ngOnInit(): void {
    this.load();
    this.watcher
      .watch((e) => e.subjectId === this.vacancyId() && e.type === 'recruiting.shortlist', () => this.active())
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(() => this.load());
  }

  protected fitTone(r: ShortlistRankDto) { return FIT_TONE[r.fit as keyof typeof FIT_TONE] ?? 'neutral'; }

  protected toggleStage(code: string): void {
    this.chosen.update((s) => { const n = new Set(s); if (!n.delete(code)) n.add(code); return n; });
  }

  protected load(): void {
    this.recruiting.getShortlist({ id: this.vacancyId() }).subscribe({
      next: (d) => this.data.set(d),
      error: () => void this.ai.refresh(), // 404: тип вимкнено — ховаємо кнопки за актуальним станом
    });
  }

  protected start(): void {
    if (this.starting()) return;
    this.starting.set(true);
    const stages = this.chosen().size ? [...this.chosen()] : null;
    this.recruiting.startShortlist({ id: this.vacancyId(), body: { stages } }).subscribe({
      next: () => { this.starting.set(false); this.load(); },
      // 404/409/422: повідомлення показав interceptor; оновлюємо доступність, щоб кнопка зникла, якщо тип вимкнено
      error: () => { this.starting.set(false); void this.ai.refresh(); },
    });
  }

  protected cancelTask(): void {
    const id = this.data()?.task.taskId;
    if (id) this.aiTasks.cancelAiTask({ id }).subscribe(() => this.load());
  }

  protected decide(r: ShortlistRankDto, decision: 'accepted' | 'rejected'): void {
    const taskId = this.data()?.task.taskId;
    if (!taskId || this.busy()) return;
    this.busy.set(true);
    this.recruiting.decideShortlist({ id: this.vacancyId(), taskId, body: { items: [{ applicationId: r.applicationId, decision }] } }).subscribe({
      next: (d) => { this.busy.set(false); this.data.set(d); this.changed.emit(); },
      error: () => this.busy.set(false),
    });
  }
}
