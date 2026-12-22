import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { InterviewDto, RecruitingService } from 'api';
import { Observable } from 'rxjs';
import { UiBadgeTone, UiButton, UiDialog, UiFormField, UiIcon, UiStatusBadge, UiToastService } from 'ui';
import { InterviewDialog } from './interview-dialog';
import { InterviewRecording } from './interview-recording';
import { dayLabel, kyivDay, kyivRange } from './interview-time';

const TONES: Record<string, UiBadgeTone> = { planned: 'accent', done: 'ok', no_show: 'bad', cancelled: 'neutral' };

/** Список співбесід із діями: файл календаря, перенести, скасувати, підсумок. Спільний для сторінки й картки найму. */
@Component({
  selector: 'app-interview-rows',
  imports: [ReactiveFormsModule, RouterLink, TranslocoPipe, UiButton, UiDialog, UiFormField, UiIcon, UiStatusBadge, InterviewDialog, InterviewRecording],
  template: `
    <ul>
      @for (i of items(); track i.id) {
        <li [class.off]="i.status === 'cancelled'" [attr.data-test]="'interview-' + i.id">
          <div class="when"><strong class="ui-mono">{{ range(i) }}</strong>@if (showDay()) { <span class="ui-mute">{{ day(i) }}</span> }</div>
          <div class="what">
            <div class="head">
              @if (showCandidate()) { <a [routerLink]="['/recruiting/applications', i.applicationId]" [queryParams]="{ tab: 'interviews' }">{{ i.candidateName }}</a> }
              <span>{{ 'interviews.kind.' + i.kind | transloco }}</span>
              <ui-status-badge [tone]="tone(i)">{{ (overdue(i) ? 'interviews.status.waiting' : 'interviews.status.' + i.status) | transloco }}</ui-status-badge>
            </div>
            @if (showCandidate()) { <span class="ui-mute">{{ i.vacancyTitle }}, {{ i.departmentName }}</span> }
            <span>{{ 'interviews.format.' + i.format | transloco }}@if (i.place) {: @if (isLink(i.place)) { <a [href]="i.place" target="_blank" rel="noopener noreferrer">{{ i.place }}</a> } @else { {{ i.place }} } }</span>
            <span class="ui-mute">{{ names(i) }}</span>
            @if (calendarNote(i); as c) { <span [class.warn]="i.calendarStatus === 'failed'" [class.ui-mute]="i.calendarStatus !== 'failed'" data-test="outlook">{{ c | transloco }}</span> }
            @if (i.note) { <span>{{ i.note }}</span> }
            @if (i.cancelReason) { <span class="ui-mute">{{ i.cancelReason }}</span> }
          </div>
          @if (i.status === 'planned' || recordable(i)) {
            <div class="actions">
              @if (recordable(i)) { <button uiButton size="sm" type="button" (click)="recording.set(i)" data-test="recording">{{ 'recording.open.' + i.recording | transloco }}</button> }
              @if (i.status === 'planned') {
              <button uiButton size="sm" variant="ghost" type="button" (click)="calendar(i)" [attr.title]="'interviews.calendar' | transloco" [attr.aria-label]="'interviews.calendar' | transloco" data-test="ics"><ui-icon name="calendar" /></button>
              @if (i.canManage) {
                @if (overdue(i)) {
                  <button uiButton size="sm" type="button" [disabled]="busy()" (click)="complete(i, true)" data-test="done">{{ 'interviews.done' | transloco }}</button>
                  <button uiButton size="sm" type="button" [disabled]="busy()" (click)="complete(i, false)" data-test="no-show">{{ 'interviews.noShow' | transloco }}</button>
                }
                <button uiButton size="sm" type="button" (click)="moving.set(i)" data-test="move">{{ 'interviews.move' | transloco }}</button>
                <button uiButton size="sm" variant="ghost" type="button" (click)="ask(i)" data-test="cancel">{{ 'interviews.cancel' | transloco }}</button>
              }
              }
            </div>
          }
        </li>
      }
    </ul>
    @if (moving(); as i) {
      <app-interview-dialog [applicationId]="i.applicationId" [candidateName]="i.candidateName" [interview]="i" (closed)="moving.set(null)" (saved)="moving.set(null); changed.emit()" />
    }
    @if (recording(); as i) { <app-interview-recording [interview]="i" (closed)="recording.set(null)" (changed)="changed.emit()" /> }
    @if (cancelling(); as i) {
      <ui-dialog [title]="'interviews.cancelTitle' | transloco" (closed)="cancelling.set(null)">
        <p>{{ i.candidateName }}, {{ day(i) }}, {{ range(i) }}</p>
        <ui-form-field #r [label]="'interviews.cancelReason' | transloco" [hint]="'interviews.cancelHint' | transloco">
          <input [id]="r.controlId" type="text" maxlength="500" [formControl]="reason" data-test="cancel-reason" />
        </ui-form-field>
        <div uiDialogActions class="actions">
          <button uiButton variant="ghost" type="button" (click)="cancelling.set(null)">{{ 'app.back' | transloco }}</button>
          <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="cancel(i)" data-test="cancel-confirm">{{ 'interviews.cancelConfirm' | transloco }}</button>
        </div>
      </ui-dialog>
    }
  `,
  styles: `
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; }
    li { display: grid; grid-template-columns: 108px minmax(0, 1fr) auto; gap: 12px; padding: 10px 0; border-top: 1px solid var(--ui-line); font-size: 13px; }
    li:first-child { border-top: 0; }
    .off .when, .off .what { opacity: 0.65; }
    .when, .what { display: flex; flex-direction: column; gap: 2px; overflow-wrap: anywhere; }
    .head { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
    .warn { color: var(--ui-warn); }
    .actions { display: flex; gap: 6px; align-items: flex-start; flex-wrap: wrap; justify-content: flex-end; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class InterviewRows {
  readonly items = input.required<readonly InterviewDto[]>();
  readonly showCandidate = input(true);
  readonly showDay = input(false);
  readonly changed = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly moving = signal<InterviewDto | null>(null);
  protected readonly recording = signal<InterviewDto | null>(null);
  protected readonly cancelling = signal<InterviewDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly reason = new FormControl('', { nonNullable: true });

  protected readonly range = (i: InterviewDto) => kyivRange(i.startsAt, i.endsAt);
  protected readonly day = (i: InterviewDto) => dayLabel(kyivDay(i.startsAt));
  /** Керівник співбесіди може внести згоду й до зустрічі; учаснику кнопка потрібна, лише коли є що слухати. Без зустрічі запису немає. */
  protected readonly recordable = (i: InterviewDto) => !!i.recording && (i.recording === 'ready' || (i.canManage && (i.status === 'planned' || i.status === 'done')));
  protected readonly names = (i: InterviewDto) => i.participants.map((p) => p.name).join(', ');
  protected readonly isLink = (place: string) => /^https?:\/\//i.test(place);
  /** Стан в Outlook: після скасування цікавий лише збій, бо зустріч лишилася в календарях. */
  protected readonly calendarNote = (i: InterviewDto): string | null =>
    !i.calendarStatus ? null
      : i.status === 'cancelled' ? (i.calendarStatus === 'failed' ? 'interviews.outlook.cancelFailed' : null)
        : i.status === 'planned' ? 'interviews.outlook.' + i.calendarStatus : null;
  /** Уже почалася, а підсумку немає. */
  protected readonly overdue = (i: InterviewDto) => i.status === 'planned' && Date.parse(i.startsAt) <= Date.now();
  protected readonly tone = (i: InterviewDto): UiBadgeTone => (this.overdue(i) ? 'warn' : (TONES[i.status] ?? 'neutral'));

  protected ask(i: InterviewDto): void {
    this.reason.reset('');
    this.cancelling.set(i);
  }

  protected cancel(i: InterviewDto): void {
    this.run(this.api.cancelInterview({ id: i.id, body: { reason: this.reason.value.trim() || null } }), 'interviews.cancelled');
  }

  protected complete(i: InterviewDto, attended: boolean): void {
    this.run(this.api.completeInterview({ id: i.id, body: { attended } }), 'interviews.completed');
  }

  private run(call: Observable<InterviewDto>, message: string): void {
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: () => {
        this.busy.set(false);
        this.cancelling.set(null);
        this.toast.success(this.i18n.translate(message));
        this.changed.emit();
      },
      error: () => this.busy.set(false),
    });
  }

  protected calendar(i: InterviewDto): void {
    this.api.getInterviewCalendar({ id: i.id }).subscribe((body) => {
      const url = URL.createObjectURL(body as unknown as Blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = 'interview.ics';
      a.click();
      URL.revokeObjectURL(url);
    });
  }
}
