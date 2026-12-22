import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ExitInterviewStatusDto, ExitReasonDto, FormDto, OffboardingService } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';
import { asksComment, trimOrNull } from '../../common';
import { ExitForm, cleanAnswers, missingAnswers } from '../exit-form';
import { EXIT_FORM_MANAGER } from '../offboarding-common';

/**
 * Анкета звільнення на картці справи: керівник заповнює свою (`exit-manager`), HRBP вносить анкету працівника зі слів чи з паперу
 * (`conversation` / `paper`). Працівник заповнює свою анкету сам у «Мій вихід».
 */
@Component({
  selector: 'app-exit-interview-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField, ExitForm],
  template: `
    <ui-dialog [title]="form()?.title ?? ('offboarding.interview.title' | transloco)" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      @if (formCode() !== managerCode) {
        <ui-form-field #md [label]="'offboarding.interview.mode' | transloco" [hint]="'offboarding.interview.modeHint' | transloco">
          <select [id]="md.controlId" (change)="mode.set($any($event.target).value)" data-test="interview-mode">
            <option value="conversation" [selected]="mode() === 'conversation'">{{ 'offboarding.interview.modes.conversation' | transloco }}</option>
            <option value="paper" [selected]="mode() === 'paper'">{{ 'offboarding.interview.modes.paper' | transloco }}</option>
          </select>
        </ui-form-field>
      }
      @if (form(); as f) {
        <app-exit-form [form]="f" [reasons]="reasons()" [(answers)]="answers" [invalid]="invalid()" />
        @if (!asksComment(f)) {
        <ui-form-field #cm [label]="'offboarding.interview.comment' | transloco">
          <textarea [id]="cm.controlId" rows="2" maxlength="2000" (input)="comment.set($any($event.target).value)" data-test="interview-comment"></textarea>
        </ui-form-field>
        }
      } @else if (failed()) {
        <p class="ui-mute">{{ 'offboarding.interview.loadFailed' | transloco }}</p>
      }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="!form() || busy()" (click)="submit()" data-test="interview-submit">{{ 'offboarding.interview.submit' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitInterviewDialog implements OnInit {
  readonly caseId = input.required<string>();
  readonly formCode = input.required<string>();
  readonly reasons = input<ExitReasonDto[]>([]);

  readonly submitted = output<ExitInterviewStatusDto[]>();
  readonly closed = output<void>();

  private readonly api = inject(OffboardingService);
  protected readonly asksComment = asksComment;
  protected readonly managerCode = EXIT_FORM_MANAGER;
  protected readonly form = signal<FormDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly mode = signal('conversation');
  protected readonly answers = signal<Record<string, unknown>>({});
  protected readonly invalid = signal<ReadonlySet<string>>(new Set());
  protected readonly comment = signal('');

  ngOnInit(): void {
    this.api.getExitForm({ code: this.formCode() }).subscribe({ next: (f) => this.form.set(f), error: () => this.failed.set(true) });
  }

  protected submit(): void {
    const f = this.form();
    if (!f || this.busy()) return;
    const missing = missingAnswers(f, this.answers());
    this.invalid.set(new Set(missing));
    if (missing.length) return;
    this.busy.set(true);
    this.api.submitExitInterview({
      id: this.caseId(),
      body: {
        formCode: f.code, answers: cleanAnswers(this.answers()), comment: trimOrNull(this.comment()),
        mode: this.formCode() === this.managerCode ? null : this.mode(), declined: false,
      },
    }).subscribe({ next: (r) => { this.busy.set(false); this.submitted.emit(r); }, error: () => this.busy.set(false) });
  }
}
