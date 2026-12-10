import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ExitCardDto, ExitInterviewAnswerDto, ExitInterviewStatusDto, ExitReferenceDto, FormDto, OffboardingService } from 'api';
import { UiButton, UiStatusBadge, UiToastService } from 'ui';
import { forkJoin, of } from 'rxjs';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ONBOARDING_STYLES } from '../common';
import { ReasonDialog } from '../dialogs/reason-dialog';
import { ExitInterviewDialog } from './dialogs/exit-interview-dialog';
import { ExitAnswers } from './exit-form';
import { EXIT_FORM_LEAVER, EXIT_FORM_MANAGER, INTERVIEW_TONE, interviewState } from './offboarding-common';

type Dialog = { kind: 'fill'; code: string } | { kind: 'decline' };

/**
 * Блок «Exit interview». Усі, хто бачить справу, бачать лише факт: «заповнено», «відмова», «проведено бесіду». Індивідуальні відповіді — лише HRBP
 * підрозділу (`canReadInterview`); кожен перегляд пишеться в журнал доступу.
 */
@Component({
  selector: 'app-exit-interview-panel',
  imports: [TranslocoPipe, UiButton, UiStatusBadge, KyivDatePipe, ReasonDialog, ExitInterviewDialog, ExitAnswers],
  template: `
    <section class="card" data-test="interview-card">
      <h2>{{ 'offboarding.interview.cardTitle' | transloco }}</h2>
      @for (code of codes; track code) {
        <div class="row line" [attr.data-test]="'interview-' + code">
          <strong class="grow">{{ 'offboarding.interview.forms.' + code | transloco }}</strong>
          @if (statusOf(code); as s) {
            <ui-status-badge [tone]="tone(s)">{{ 'offboarding.interview.state.' + state(s) | transloco }}</ui-status-badge>
            @if (s.submittedAt) { <span class="ui-mono ui-mute">{{ s.submittedAt | kyivDate }}</span> }
          }
          @if (open() && code === managerCode && canFillManager() && !isDone(code)) {
            <button uiButton size="sm" variant="primary" type="button" (click)="dialog.set({ kind: 'fill', code })" data-test="fill-manager">{{ 'offboarding.interview.fillManager' | transloco }}</button>
          }
          @if (open() && code === leaverCode && canEnter() && !isDone(code)) {
            <button uiButton size="sm" type="button" (click)="dialog.set({ kind: 'fill', code })" data-test="fill-leaver">{{ 'offboarding.interview.enter' | transloco }}</button>
            <button uiButton size="sm" variant="ghost" type="button" (click)="dialog.set({ kind: 'decline' })" data-test="decline-leaver">{{ 'offboarding.interview.decline' | transloco }}</button>
          }
        </div>
      }
      @if (!card().canReadInterview) {
        <p class="ui-mute small" data-test="interview-hidden">{{ 'offboarding.interview.hidden' | transloco }}</p>
      } @else if (anySubmitted()) {
        <div class="row">
          <button uiButton size="sm" type="button" [disabled]="loading()" (click)="show()" data-test="interview-show">
            {{ (answers() === null ? 'offboarding.interview.show' : 'offboarding.interview.refresh') | transloco }}</button>
          <span class="ui-mute small">{{ 'offboarding.interview.logged' | transloco }}</span>
        </div>
        @for (a of answers() ?? []; track a.id) {
          <div class="answers" [attr.data-test]="'answers-' + a.formCode">
            <h3>{{ 'offboarding.interview.forms.' + a.formCode | transloco }}
              <span class="ui-mute">· {{ 'offboarding.interview.state.' + (a.declined ? 'declined' : a.mode === 'self' ? 'filled' : a.mode) | transloco }}
                @if (a.authorName) { · {{ a.authorName }} }</span></h3>
            @if (a.purged) { <p class="ui-mute">{{ 'offboarding.interview.purged' | transloco }}</p> }
            @else if (a.declined) { <p class="ui-mute">{{ 'offboarding.interview.declinedNote' | transloco }}</p> }
            @else {
              <app-exit-answers [form]="forms()[a.formCode] ?? null" [answers]="a.answers" [reasons]="reference()?.reasons ?? []" />
              @if (a.comment) { <p class="comment">{{ a.comment }}</p> }
            }
          </div>
        }
      }
    </section>

    @if (dialog(); as d) {
      @switch (d.kind) {
        @case ('fill') {
          <app-exit-interview-dialog [caseId]="card().id" [formCode]="d.code" [reasons]="reference()?.reasons ?? []"
                                     (submitted)="done('offboarding.interview.saved')" (closed)="dialog.set(null)" />
        }
        @case ('decline') {
          <app-reason-dialog [title]="'offboarding.interview.declineTitle' | transloco" [message]="'offboarding.interview.declineText' | transloco" [withText]="false"
                             [confirmLabel]="'offboarding.interview.decline' | transloco" (confirmed)="decline()" (closed)="dialog.set(null)" />
        }
      }
    }
  `,
  styles: `${ONBOARDING_STYLES}
    .line { padding: 4px 0; border-top: 1px solid var(--ui-line); } .line:first-of-type { border-top: 0; }
    .small { font-size: 12px; margin: 0; }
    .answers { border-top: 1px solid var(--ui-line); padding-top: 10px; display: flex; flex-direction: column; gap: 8px; }
    .comment { margin: 0; font-size: 12px; background: var(--ui-bg-2); border-radius: 6px; padding: 4px 8px; white-space: pre-wrap; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitInterviewPanel {
  readonly card = input.required<ExitCardDto>();
  readonly reference = input<ExitReferenceDto | null>(null);
  readonly changed = output<void>();

  private readonly api = inject(OffboardingService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly codes = [EXIT_FORM_LEAVER, EXIT_FORM_MANAGER];
  protected readonly leaverCode = EXIT_FORM_LEAVER;
  protected readonly managerCode = EXIT_FORM_MANAGER;
  protected readonly dialog = signal<Dialog | null>(null);
  protected readonly answers = signal<ExitInterviewAnswerDto[] | null>(null);
  protected readonly forms = signal<Record<string, FormDto>>({});
  protected readonly loading = signal(false);

  protected readonly open = computed(() => this.card().status === 'in_progress' && this.auth.hasPermission(PERMISSIONS.offboardingInterviewRespond));
  /** Анкету керівника заповнює керівник справи; бекенд остаточно перевіряє, що це саме він. */
  protected readonly canFillManager = computed(() => this.card().canApprove && !this.card().managerMissing);
  protected readonly canEnter = computed(() => this.card().canReadInterview);
  protected readonly anySubmitted = computed(() => this.card().interviews.some((i) => i.submitted));

  protected statusOf = (code: string): ExitInterviewStatusDto | undefined => this.card().interviews.find((i) => i.formCode === code);
  protected isDone = (code: string): boolean => this.statusOf(code)?.submitted ?? false;
  protected state = (s: ExitInterviewStatusDto): string => interviewState(s);
  protected tone = (s: ExitInterviewStatusDto) => INTERVIEW_TONE[interviewState(s)] ?? 'neutral';

  protected show(): void {
    this.loading.set(true);
    this.api.getExitInterviews({ id: this.card().id }).subscribe({
      next: (r) => {
        const codes = [...new Set(r.interviews.filter((i) => !i.declined && !i.purged).map((i) => i.formCode))];
        const missing = codes.filter((c) => !this.forms()[c]);
        (missing.length ? forkJoin(missing.map((c) => this.api.getExitForm({ code: c }))) : of([] as FormDto[])).subscribe({
          next: (fs) => { this.forms.update((m) => ({ ...m, ...Object.fromEntries(fs.map((f) => [f.code, f])) })); this.answers.set(r.interviews); this.loading.set(false); },
          error: () => { this.answers.set(r.interviews); this.loading.set(false); },
        });
      },
      error: () => this.loading.set(false),
    });
  }

  protected decline(): void {
    this.dialog.set(null);
    this.api.submitExitInterview({
      id: this.card().id, body: { formCode: EXIT_FORM_LEAVER, mode: 'conversation', declined: true, answers: {}, comment: null },
    }).subscribe(() => this.done('offboarding.interview.declinedDone'));
  }

  protected done(key: string): void {
    this.dialog.set(null);
    this.answers.set(null);
    this.toast.success(this.i18n.translate(key));
    this.changed.emit();
  }
}
