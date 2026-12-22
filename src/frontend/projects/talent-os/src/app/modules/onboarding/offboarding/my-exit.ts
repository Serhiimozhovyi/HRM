import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ExitReasonDto, FormDto, MyExitDto, OffboardingService, TaskDto } from 'api';
import { UiButton, UiEmptyState, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { ONBOARDING_STYLES, TASK_STATUS_TONE, asksComment, trimOrNull } from '../common';
import { CompleteDialog } from '../dialogs/complete-dialog';
import { ReasonDialog } from '../dialogs/reason-dialog';
import { ExitForm, cleanAnswers, missingAnswers } from './exit-form';
import { EXIT_FORM_LEAVER, INTERVIEW_TONE, interviewState } from './offboarding-common';

/**
 * «Мій вихід» працівника: останній день, власні пункти обхідного листа й анкета exit interview (до кінця останнього дня; можна відмовитися).
 * Причини, рекомендації керівника, анкета керівника й чужі пункти працівникові не показуються.
 */
@Component({
  selector: 'app-my-exit',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiEmptyState, UiStatusBadge, KyivDatePipe, CompleteDialog, ReasonDialog, ExitForm],
  template: `
    <ui-page-header [title]="'offboarding.my.title' | transloco" [subtitle]="'offboarding.my.subtitle' | transloco" />
    @if (state() === 'off') {
      <ui-empty-state icon="info" [title]="'offboarding.off.title' | transloco" [description]="'offboarding.my.noCase' | transloco" data-test="my-none" />
    } @else if (data(); as d) {
      <section class="card hero" data-test="my-hero">
        <h2>{{ 'offboarding.my.hello' | transloco: { position: d.positionName } }}</h2>
        <p>{{ d.departmentName }} · {{ 'offboarding.my.lastDay' | transloco }} <strong class="ui-mono" data-test="my-last-day">{{ d.lastDay | kyivDate }}</strong></p>
        <p class="ui-mute">{{ (d.status === 'separated' ? 'offboarding.my.separated' : 'offboarding.my.lead') | transloco }}</p>
      </section>

      <div class="grid2">
        <section class="card" data-test="my-tasks">
          <h2>{{ 'offboarding.my.tasks' | transloco }}</h2>
          @for (t of d.tasks; track t.id) {
            <article class="task" [attr.data-status]="t.status" [attr.data-test]="'my-task-' + t.category">
              <div class="grow">
                <strong [class.closed]="isClosed(t)">{{ t.title }}</strong>
                @if (t.description) { <div class="ui-mute">{{ t.description }}</div> }
                @if (t.dueDate) { <div class="ui-mute small">{{ 'onboarding.task.due' | transloco }} <span class="ui-mono">{{ t.dueDate | kyivDate }}</span></div> }
              </div>
              <ui-status-badge [tone]="tone(t.status)">{{ 'onboarding.taskStatus.' + t.status | transloco }}</ui-status-badge>
              @if (t.status === 'open' && d.status === 'in_progress') {
                <button uiButton size="sm" type="button" (click)="completing.set(t)" data-test="my-task-complete">{{ 'onboarding.task.complete' | transloco }}</button>
              }
            </article>
          } @empty { <p class="ui-mute">{{ 'offboarding.my.noTasks' | transloco }}</p> }
        </section>

        <section class="card" data-test="my-interview">
          <h2>{{ 'offboarding.my.interview' | transloco }}</h2>
          @if (status(); as s) {
            <div class="row">
              <ui-status-badge [tone]="tone2(s)" data-test="my-interview-state">{{ 'offboarding.interview.state.' + stateOf(s) | transloco }}</ui-status-badge>
              @if (s.submittedAt) { <span class="ui-mono ui-mute">{{ s.submittedAt | kyivDate }}</span> }
            </div>
          }
          @if (d.interviewOpen) {
            <p class="ui-mute small">{{ 'offboarding.my.interviewNote' | transloco }}</p>
            @if (form(); as f) {
              <app-exit-form [form]="f" [reasons]="reasons()" [(answers)]="answers" [invalid]="invalid()" />
              @if (!asksComment(f)) { <label class="field">{{ 'offboarding.interview.comment' | transloco }}
                <textarea rows="2" maxlength="2000" (input)="comment.set($any($event.target).value)" data-test="my-comment"></textarea></label> }
              <div class="row">
                <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="my-submit">{{ 'offboarding.interview.submit' | transloco }}</button>
                <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="declining.set(true)" data-test="my-decline">{{ 'offboarding.my.decline' | transloco }}</button>
              </div>
            } @else if (formFailed()) {
              <p class="ui-mute" data-test="my-form-failed">{{ 'offboarding.interview.loadFailed' | transloco }}</p>
            }
          } @else if (status()?.submitted) {
            <p class="ui-mute" data-test="my-thanks">{{ (status()?.declined ? 'offboarding.my.declinedThanks' : 'offboarding.my.thanks') | transloco }}</p>
          } @else {
            <p class="ui-mute" data-test="my-closed">{{ 'offboarding.my.interviewClosed' | transloco }}</p>
          }
        </section>
      </div>
      <p class="ui-mute small" data-test="my-contact">{{ 'offboarding.my.contact' | transloco }}</p>
    } @else if (state() === 'loading') {
      <p class="ui-mute">{{ 'app.loading' | transloco }}</p>
    }

    @if (completing(); as t) {
      <app-complete-dialog [taskId]="t.id" [title]="t.title" [category]="t.category" [documentRequired]="t.documentRequired" [ownCase]="true" (done)="onTaskDone()" (closed)="completing.set(null)" />
    }
    @if (declining()) {
      <app-reason-dialog [title]="'offboarding.my.declineTitle' | transloco" [message]="'offboarding.my.declineText' | transloco" [withText]="false"
                         [confirmLabel]="'offboarding.my.decline' | transloco" [danger]="true" (confirmed)="decline()" (closed)="declining.set(false)" />
    }
  `,
  styles: `${ONBOARDING_STYLES}
    :host { display: block; }
    .hero { margin-bottom: 16px; background: var(--ui-acc-2); border-color: var(--ui-acc-3); }
    .hero p { margin: 0; }
    .task { display: flex; gap: 10px; align-items: center; padding: 8px 0; border-top: 1px solid var(--ui-line); }
    h2 + .task { border-top: 0; }
    .closed { color: var(--ui-mute); text-decoration: line-through; }
    .small { font-size: 12px; margin: 0; }
    .field { display: flex; flex-direction: column; gap: 4px; font-size: 13px; font-weight: 500; }
    textarea { border: 1px solid var(--ui-line-2); border-radius: 7px; padding: 8px 10px; font: 400 13px var(--ui-sans); resize: vertical; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyExit implements OnInit {
  private readonly api = inject(OffboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);

  protected readonly data = signal<MyExitDto | null>(null);
  protected readonly state = signal<'loading' | 'ok' | 'off'>('loading');
  protected readonly form = signal<FormDto | null>(null);
  protected readonly formFailed = signal(false);
  protected readonly reasons = computed<ExitReasonDto[]>(() => this.data()?.reasons ?? []);
  protected readonly answers = signal<Record<string, unknown>>({});
  protected readonly invalid = signal<ReadonlySet<string>>(new Set());
  protected readonly asksComment = asksComment;
  protected readonly comment = signal('');
  protected readonly busy = signal(false);
  protected readonly completing = signal<TaskDto | null>(null);
  protected readonly declining = signal(false);
  protected readonly status = computed(() => this.data()?.interviews.find((i) => i.formCode === EXIT_FORM_LEAVER));

  protected tone = (s: string) => TASK_STATUS_TONE[s] ?? 'neutral';
  protected stateOf = interviewState;
  protected tone2 = (s: Parameters<typeof interviewState>[0]) => INTERVIEW_TONE[interviewState(s)] ?? 'neutral';
  protected isClosed = (t: TaskDto) => ['done', 'not_needed', 'cancelled'].includes(t.status);

  ngOnInit(): void {
    this.load();
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
  }

  private load(): void {
    this.api.getMyExit().subscribe({
      next: (d) => {
        this.data.set(d);
        this.state.set('ok');
        if (d.interviewOpen && !this.form()) this.loadForm();
      },
      error: (e: unknown) => { if (e instanceof HttpErrorResponse && e.status === 404) this.state.set('off'); },
    });
  }

  private loadForm(): void {
    this.api.getExitForm({ code: EXIT_FORM_LEAVER }, quietContext()).subscribe({ next: (f) => this.form.set(f), error: () => this.formFailed.set(true) });
  }

  protected submit(): void {
    const f = this.form();
    if (!f || this.busy()) return;
    const missing = missingAnswers(f, this.answers());
    this.invalid.set(new Set(missing));
    if (missing.length) return;
    this.busy.set(true);
    this.api.submitMyExitInterview({ body: { answers: cleanAnswers(this.answers()), comment: trimOrNull(this.comment()), declined: false } })
      .subscribe({ next: (d) => this.afterSubmit(d, 'offboarding.my.submitted'), error: () => this.busy.set(false) });
  }

  protected decline(): void {
    this.declining.set(false);
    if (this.busy()) return;
    this.busy.set(true);
    this.api.submitMyExitInterview({ body: { answers: {}, comment: null, declined: true } })
      .subscribe({ next: (d) => this.afterSubmit(d, 'offboarding.my.declinedDone'), error: () => this.busy.set(false) });
  }

  private afterSubmit(d: MyExitDto, key: string): void {
    this.busy.set(false);
    this.data.set(d);
    this.toast.success(this.i18n.translate(key));
  }

  protected onTaskDone(): void {
    this.completing.set(null);
    this.toast.success(this.i18n.translate('onboarding.task.completed'));
    this.load();
  }
}

function quietContext(): HttpContext { return new HttpContext().set(SILENT_ERRORS, true); }
