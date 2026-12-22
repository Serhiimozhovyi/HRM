import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AiTasksService, FilesService, InterviewDto, InterviewRecordingContentDto, InterviewRecordingDto, RecruitingService } from 'api';
import { Observable, filter, timer } from 'rxjs';
import { UiBadgeTone, UiButton, UiDateInput, UiDialog, UiDrawer, UiFormField, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { AI_TYPES, AiAvailability } from '../../../core/ai/ai-availability.service';
import { AiTaskStatus } from '../../../core/ai/ai-task-status';
import { AiTaskWatcher, isActiveStatus } from '../../../core/ai/ai-task-watcher';
import { AuthService } from '../../../core/auth/auth.service';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { PERMISSIONS } from '../../../core/permissions';
import { dayLabel, kyivDay, kyivRange } from './interview-time';

/** Те саме обмеження, що на сервері (`RecordingRules`). */
export const RECORDING_MAX_BYTES = 60 * 1024 * 1024;
export const RECORDING_EXTENSIONS = ['mp3', 'm4a', 'ogg', 'wav', 'webm', 'mp4'] as const;
export const TRANSCRIPT_MAX = 100_000;
const ERASE_POLL_MS = 10_000;

const CONSENT_TONES: Record<string, UiBadgeTone> = { given: 'ok', refused: 'neutral', withdrawn: 'warn' };
const MATCH_TONES: Record<string, UiBadgeTone> = { confirmed: 'ok', partial: 'warn', missing: 'neutral' };
type Confirm = 'delete' | 'withdraw';

/**
 * Запис співбесіди: згода кандидата, файл, розшифровка й огляд AI. Без внесеної згоди додати нічого не можна,
 * а відмова чи відкликання стирають усе збережене. Огляд AI не ставить балів і не радить, кого брати.
 */
@Component({
  selector: 'app-interview-recording',
  imports: [ReactiveFormsModule, TranslocoPipe, KyivDatePipe, UiButton, UiDateInput, UiDialog, UiDrawer, UiFormField, UiIcon, UiStatusBadge, AiTaskStatus],
  template: `
    <ui-drawer [title]="'recording.title' | transloco" [subtitle]="subtitle()" (closed)="closed.emit()">
      @if (failed()) {
        <div class="row" role="alert" data-test="rec-error">
          <span class="ui-mute">{{ 'recording.loadError' | transloco }}</span>
          <button uiButton size="sm" type="button" (click)="load()">{{ 'peek.retry' | transloco }}</button>
        </div>
      }
      @if (rec(); as r) {
        <section data-test="rec-consent">
          <h3>{{ 'recording.consent.title' | transloco }}</h3>
          @if (r.consent) {
            <div class="row">
              <ui-status-badge [tone]="consentTone()">{{ 'recording.consent.' + r.consent | transloco }}</ui-status-badge>
              <span class="ui-mute">{{ r.consentOn | kyivDate }}@if (r.consentMethod) {, {{ 'recording.method.' + r.consentMethod | transloco }}}@if (r.consentByName) {. {{ 'recording.consent.by' | transloco: { name: r.consentByName } }}}</span>
            </div>
          } @else { <p class="ui-mute">{{ (r.canManage ? 'recording.consent.ask' : 'recording.consent.none') | transloco }}</p> }
          @if (r.canManage && !r.erasePending) {
            @if (asking() || !r.consent) {
              <form [formGroup]="consentForm" (ngSubmit)="saveConsent()" novalidate>
                <fieldset>
                  <legend>{{ 'recording.consent.answer' | transloco }}</legend>
                  @for (c of answers(); track c) {
                    <label><input type="radio" formControlName="consent" [value]="c" [attr.data-test]="'consent-' + c" /> {{ 'recording.answer.' + c | transloco }}</label>
                  }
                </fieldset>
                @if (consentForm.value.consent !== 'refused') {
                  <ui-form-field #m [label]="'recording.consent.how' | transloco" [required]="true">
                    <select [id]="m.controlId" formControlName="method" data-test="consent-method">
                      @for (x of methods; track x) { <option [value]="x">{{ 'recording.method.' + x | transloco }}</option> }
                    </select>
                  </ui-form-field>
                }
                <ui-form-field #d [label]="'recording.consent.on' | transloco" [required]="true">
                  <ui-date-input [inputId]="d.controlId" formControlName="on" />
                </ui-form-field>
                <div class="row">
                  <button uiButton variant="primary" type="submit" [disabled]="busy() || consentForm.invalid" data-test="consent-save">{{ 'app.save' | transloco }}</button>
                  @if (r.consent) { <button uiButton variant="ghost" type="button" (click)="asking.set(false)">{{ 'app.back' | transloco }}</button> }
                </div>
              </form>
            } @else {
              <button uiButton size="sm" type="button" (click)="ask()" data-test="consent-change">{{ 'recording.consent.change' | transloco }}</button>
            }
          }
        </section>

        @if (r.erasePending) {
          <p class="note" role="status" data-test="rec-erasing">{{ 'recording.erasing' | transloco }}</p>
        } @else if (r.erasedAt) {
          <p class="note" data-test="rec-erased">{{ 'recording.erased.' + (r.eraseReason ?? 'manual') | transloco: { date: (r.erasedAt | kyivDate) } }}</p>
        }

        @if (r.consent === 'given' && !r.erasePending) {
          <section data-test="rec-file">
            <h3>{{ 'recording.file.title' | transloco }}</h3>
            @if (r.fileId) {
              <div class="row">
                <span class="name">{{ r.fileName }}</span><span class="ui-mute">{{ sizeText() }}, {{ 'recording.file.source.' + r.fileSource | transloco }}</span>
              </div>
              @if (audio(); as src) { <audio controls [src]="src" [attr.aria-label]="r.fileName" data-test="rec-audio"></audio> }
              <div class="row">
                @if (!audio()) { <button uiButton type="button" [disabled]="busy()" (click)="listen(r.fileId)" data-test="rec-listen">{{ (busy() ? 'recording.file.loading' : 'recording.file.listen') | transloco }}</button> }
                @if (audio(); as src) { <a class="save" [href]="src" [download]="r.fileName"><ui-icon name="download" [size]="14" /> {{ 'recording.file.download' | transloco }}</a> }
              </div>
            } @else if (r.canAdd) {
              <div class="row">
                @if (r.canFetch) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="fetch()" data-test="rec-fetch"><ui-icon name="download" [size]="14" /> {{ 'recording.file.fetch' | transloco }}</button> }
                <button uiButton type="button" [disabled]="busy()" (click)="picker.click()" data-test="rec-upload"><ui-icon name="upload" [size]="14" /> {{ (uploading() ? 'recording.file.uploading' : 'recording.file.upload') | transloco }}</button>
                <input #picker type="file" hidden [accept]="accept" (change)="upload(picker)" data-test="rec-input" />
              </div>
              <p class="ui-mute">{{ (r.canFetch && !r.erasedAt ? 'recording.file.hintFetch' : 'recording.file.hint') | transloco }}</p>
              @if (fileProblem(); as p) { <p class="bad" role="alert" data-test="rec-file-problem">{{ p | transloco }}</p> }
            } @else { <p class="ui-mute" data-test="rec-later">{{ (r.canManage ? 'recording.file.later' : 'recording.file.none') | transloco }}</p> }
          </section>

          @if (r.hasTranscript || r.canAdd) {
            <section data-test="rec-transcript">
              <h3>{{ 'recording.transcript.title' | transloco }}</h3>
              @if (editing()) {
                <textarea rows="12" [formControl]="transcript" [attr.maxlength]="transcriptMax" [attr.aria-label]="'recording.transcript.title' | transloco" [placeholder]="'recording.transcript.placeholder' | transloco" data-test="transcript-text"></textarea>
                <div class="row">
                  <button uiButton variant="primary" type="button" [disabled]="busy() || !transcript.value.trim()" (click)="saveTranscript()" data-test="transcript-save">{{ 'app.save' | transloco }}</button>
                  <button uiButton variant="ghost" type="button" (click)="editing.set(false)">{{ 'app.back' | transloco }}</button>
                </div>
              } @else if (r.hasTranscript) {
                @if (content()?.transcript; as t) {
                  <pre tabindex="0" [attr.aria-label]="'recording.transcript.title' | transloco" data-test="transcript">{{ t }}</pre>
                  @if (r.canAdd) { <button uiButton size="sm" type="button" (click)="edit(t)" data-test="transcript-edit"><ui-icon name="pencil" [size]="14" /> {{ 'recording.transcript.edit' | transloco }}</button> }
                }
              } @else {
                <p class="ui-mute">{{ 'recording.transcript.none' | transloco }}</p>
                <button uiButton size="sm" type="button" (click)="edit('')" data-test="transcript-add"><ui-icon name="plus" [size]="14" /> {{ 'recording.transcript.add' | transloco }}</button>
              }
            </section>
          }

          @if (r.hasTranscript && (r.review.status || canReview() || notApproved())) {
            <section data-test="rec-review">
              <h3><ui-icon name="sparkles" [size]="14" /> {{ 'recording.review.title' | transloco }}</h3>
              <p class="ui-mute">{{ 'recording.review.about' | transloco }}</p>
              @if (r.review.status) {
                <app-ai-task-status [status]="r.review.status" [errorCode]="r.review.errorCode" [model]="r.review.model" [finishedAt]="r.review.finishedAt"
                                    [canCancel]="canCancel" [canRetry]="canReview()" (cancelTask)="cancelTask()" (retryTask)="review()" />
              }
              @if (canReview() && (!r.review.status || r.review.status === 'completed')) {
                <button uiButton size="sm" type="button" class="ai-btn" [disabled]="busy()" (click)="review()" data-test="review-start">{{ (r.review.status ? 'recording.review.again' : 'recording.review.start') | transloco }}</button>
              } @else if (notApproved()) { <p class="ui-mute">{{ 'recording.review.notApproved' | transloco }}</p> }
              @if (content()?.review; as v) {
                <div class="ai" data-test="review">
                  <p>{{ v.summary }}</p>
                  <ul class="points">
                    @for (p of v.points; track $index) {
                      <li><div class="row"><strong>{{ p.requirement }}</strong><ui-status-badge [tone]="matchTone(p.match)">{{ 'recording.match.' + p.match | transloco }}</ui-status-badge></div>
                        @if (p.evidence) { <span class="ui-mute">{{ p.evidence }}</span> }</li>
                    }
                  </ul>
                  @for (b of blocks(); track b.key) {
                    <h4>{{ 'recording.review.' + b.key | transloco }}</h4>
                    <ul>@for (x of b.items; track $index) { <li>{{ x }}</li> }</ul>
                  }
                </div>
              }
            </section>
          }
          @if (r.deleteOn) { <p class="ui-mute" data-test="rec-delete-on">{{ 'recording.deleteOn' | transloco: { date: (r.deleteOn | kyivDate) } }}</p> }
          @if (r.canManage && hasContent()) {
            <button uiButton class="del" variant="ghost" size="sm" type="button" [disabled]="busy()" (click)="confirming.set('delete')" data-test="rec-delete"><ui-icon name="trash" [size]="14" /> {{ 'recording.delete' | transloco }}</button>
          }
        }
      }
    </ui-drawer>
    @if (confirming(); as c) {
      <ui-dialog [title]="'recording.confirm.' + c + '.title' | transloco" (closed)="confirming.set(null)">
        <p>{{ 'recording.confirm.' + c + '.text' | transloco }}</p>
        <div uiDialogActions class="row">
          <button uiButton variant="ghost" type="button" (click)="confirming.set(null)">{{ 'app.back' | transloco }}</button>
          <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="confirm(c)" data-test="rec-confirm">{{ 'recording.confirm.' + c + '.yes' | transloco }}</button>
        </div>
      </ui-dialog>
    }
  `,
  styles: `
    section { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; font-size: 13px; border-top: 1px solid var(--ui-line); padding-top: 12px; }
    section:first-of-type { border-top: 0; padding-top: 0; }
    .del { align-self: flex-start; }
    h3 { font-size: 13px; font-weight: 600; margin: 0; display: flex; gap: 6px; align-items: center; }
    h4 { font-size: 12px; font-weight: 600; margin: 8px 0 2px; }
    p { margin: 0; font-size: 13px; }
    .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    form { display: flex; flex-direction: column; gap: 10px; align-self: stretch; }
    fieldset { border: 0; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; } legend { font-weight: 500; margin-bottom: 4px; padding: 0; }
    .name { overflow-wrap: anywhere; font-weight: 500; }
    .note { background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 10px; }
    .bad { color: var(--ui-bad); }
    audio { width: 100%; }
    .save { display: inline-flex; gap: 6px; align-items: center; }
    textarea { font: inherit; width: 100%; }
    pre { white-space: pre-wrap; overflow-wrap: anywhere; font: 13px/1.5 var(--ui-sans); margin: 0; background: var(--ui-bg-2); padding: 10px; border-radius: var(--ui-r); max-height: 320px; overflow: auto; width: 100%; box-sizing: border-box; }
    .ai-btn { color: var(--ui-ai); border-color: var(--ui-ai-3); }
    .ai { background: var(--ui-ai-2); border: 1px solid var(--ui-ai-3); border-radius: var(--ui-r); padding: 10px 12px; align-self: stretch; }
    .ai ul { margin: 0; padding-left: 18px; } .ai .points { list-style: none; padding: 0; margin-top: 8px; display: flex; flex-direction: column; gap: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class InterviewRecording implements OnInit {
  readonly interview = input.required<InterviewDto>();
  readonly closed = output<void>();
  /** Стан запису змінився: список має показати нову позначку. */
  readonly changed = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly files = inject(FilesService);
  private readonly aiTasks = inject(AiTasksService);
  private readonly ai = inject(AiAvailability);
  private readonly watcher = inject(AiTaskWatcher);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);

  protected readonly methods = ['written', 'email', 'verbal'] as const;
  protected readonly accept = RECORDING_EXTENSIONS.map((e) => '.' + e).join(',');
  protected readonly transcriptMax = TRANSCRIPT_MAX;
  protected readonly rec = signal<InterviewRecordingDto | null>(null);
  protected readonly content = signal<InterviewRecordingContentDto | null>(null);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly uploading = signal(false);
  protected readonly asking = signal(false);
  protected readonly editing = signal(false);
  protected readonly confirming = signal<Confirm | null>(null);
  protected readonly fileProblem = signal<string | null>(null);
  protected readonly audio = signal<string | null>(null);

  protected readonly consentForm = new FormGroup({
    consent: new FormControl('given', { nonNullable: true, validators: [Validators.required] }),
    method: new FormControl('verbal', { nonNullable: true }),
    on: new FormControl(kyivDay(new Date()), { nonNullable: true, validators: [Validators.required] }),
  });
  protected readonly transcript = new FormControl('', { nonNullable: true });

  protected readonly canCancel = this.auth.hasPermission(PERMISSIONS.aiTaskView);
  private readonly canRequest = this.auth.hasPermission(PERMISSIONS.aiRequest);
  protected readonly canReview = computed(() => this.canRequest && this.ai.isAvailable(AI_TYPES.interviewReview, 'interview'));
  protected readonly notApproved = computed(() => this.canRequest && this.ai.status(AI_TYPES.interviewReview, 'interview') === 'not_approved');
  protected readonly subtitle = computed(() => {
    const i = this.interview();
    return `${i.candidateName}, ${dayLabel(kyivDay(i.startsAt))}, ${kyivRange(i.startsAt, i.endsAt)}`;
  });
  protected readonly consentTone = computed(() => CONSENT_TONES[this.rec()?.consent ?? ''] ?? 'neutral');
  protected readonly matchTone = (m: string): UiBadgeTone => MATCH_TONES[m] ?? 'neutral';
  /** Відкликати можна лише дану згоду, тож варіант залежить від попередньої відповіді. */
  protected readonly answers = computed(() => (this.rec()?.consent === 'given' ? ['given', 'withdrawn'] : ['given', 'refused']));
  protected readonly hasContent = computed(() => !!this.rec()?.fileId || !!this.rec()?.hasTranscript);
  protected readonly sizeText = computed(() => {
    const mb = Number(this.rec()?.fileSize ?? 0) / 1024 / 1024;
    return this.i18n.translate('recording.file.size', { n: mb < 0.1 ? '0,1' : mb.toFixed(1).replace('.', ',') });
  });
  protected readonly blocks = computed(() => {
    const v = this.content()?.review;
    return (['strengths', 'concerns', 'followUpQuestions'] as const).map((key) => ({ key, items: v?.[key] ?? [] })).filter((b) => b.items.length > 0);
  });

  constructor() {
    this.destroyRef.onDestroy(() => this.dropAudio());
  }

  ngOnInit(): void {
    void this.ai.load();
    this.load();
    this.watcher.watch((e) => e.type === AI_TYPES.interviewReview && e.subjectId === this.interview().id, () => isActiveStatus(this.rec()?.review.status))
      .pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
    // Стирає Worker: поки триває, перечитуємо стан.
    timer(ERASE_POLL_MS, ERASE_POLL_MS).pipe(filter(() => !!this.rec()?.erasePending), takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
  }

  protected load(): void {
    this.api.getInterviewRecording({ id: this.interview().id }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (r) => { this.failed.set(false); this.show(r); },
      error: (e: HttpErrorResponse) => {
        this.failed.set(true);
        // Доступ чи функцію забрали, поки панель відкрита: нічого з прочитаного не лишаємо.
        if (e.status === 403 || e.status === 404) { this.rec.set(null); this.content.set(null); this.dropAudio(); }
      },
    });
  }

  private show(r: InterviewRecordingDto): void {
    this.rec.set(r);
    if (!r.fileId) this.dropAudio();
    if (r.hasTranscript) this.api.getInterviewRecordingContent({ id: r.interviewId }).subscribe((c) => { if (this.rec()?.hasTranscript) this.content.set(c); });
    else this.content.set(null);
  }

  protected ask(): void {
    this.consentForm.reset({ consent: this.rec()?.consent === 'given' ? 'withdrawn' : 'given', method: 'verbal', on: kyivDay(new Date()) });
    this.asking.set(true);
  }

  protected saveConsent(): void {
    if (this.consentForm.invalid) return;
    if (this.consentForm.getRawValue().consent === 'withdrawn' && this.hasContent()) this.confirming.set('withdraw');
    else this.sendConsent();
  }

  private sendConsent(): void {
    const v = this.consentForm.getRawValue();
    this.run(this.api.setRecordingConsent({ id: this.interview().id, body: { consent: v.consent, on: v.on, method: v.consent === 'refused' ? null : v.method } }), 'recording.consent.saved');
  }

  protected confirm(what: Confirm): void {
    if (what === 'withdraw') this.sendConsent();
    else this.run(this.api.deleteInterviewRecording({ id: this.interview().id }), 'recording.deleted');
  }

  protected fetch(): void { this.run(this.api.fetchInterviewRecording({ id: this.interview().id }), 'recording.file.added'); }

  protected upload(picker: HTMLInputElement): void {
    const file = picker.files?.[0];
    picker.value = '';
    if (!file) return;
    const ext = file.name.split('.').pop()?.toLowerCase() ?? '';
    this.fileProblem.set(!(RECORDING_EXTENSIONS as readonly string[]).includes(ext) ? 'recording.file.badType' : file.size > RECORDING_MAX_BYTES ? 'recording.file.tooLarge' : null);
    if (this.fileProblem()) return;
    this.uploading.set(true);
    this.run(this.api.uploadInterviewRecording({ id: this.interview().id, body: { file } }), 'recording.file.added');
  }

  protected edit(text: string): void {
    this.transcript.reset(text);
    this.editing.set(true);
  }

  protected saveTranscript(): void {
    this.run(this.api.setInterviewTranscript({ id: this.interview().id, body: { text: this.transcript.value.trim() } }), 'recording.transcript.saved');
  }

  protected listen(fileId: string): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.files.getFile({ id: fileId }).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (body) => { this.busy.set(false); this.dropAudio(); this.audio.set(URL.createObjectURL(body as unknown as Blob)); },
      error: () => this.busy.set(false),
    });
  }

  protected review(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.startInterviewReview({ id: this.interview().id }).subscribe({
      next: () => { this.busy.set(false); this.load(); },
      error: () => { this.busy.set(false); void this.ai.refresh(); },
    });
  }

  protected cancelTask(): void {
    const id = this.rec()?.review.taskId;
    if (id) this.aiTasks.cancelAiTask({ id }).subscribe(() => this.load());
  }

  private run(call: Observable<InterviewRecordingDto>, message: string): void {
    if (this.busy()) return;
    this.busy.set(true);
    const settle = () => { this.busy.set(false); this.uploading.set(false); this.confirming.set(null); };
    call.subscribe({
      next: (r) => {
        settle();
        this.asking.set(false);
        this.editing.set(false);
        this.toast.success(this.i18n.translate(message));
        this.show(r);
        this.changed.emit();
      },
      error: () => { settle(); this.load(); },
    });
  }

  private dropAudio(): void {
    const url = this.audio();
    if (url) URL.revokeObjectURL(url);
    this.audio.set(null);
  }
}
