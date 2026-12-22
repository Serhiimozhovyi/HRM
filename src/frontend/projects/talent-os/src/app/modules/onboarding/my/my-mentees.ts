import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CheckpointDto, MenteeDto, MyFormTodoDto, OnboardingService, QueueTaskDto } from 'api';
import { UiButton, UiEmptyState, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { CASE_STATUS_TONE, CHECKPOINT_TONE, ONBOARDING_STYLES, TASK_STATUS_TONE } from '../common';
import { CompleteDialog } from '../dialogs/complete-dialog';
import { FormDialog } from '../dialogs/form-dialog';
import { OnboardingFeatures } from '../onboarding-features';

/** «Мої підопічні» наставника: прогрес підопічного, мої задачі й анкети за ним, найближчі контрольні точки й зустрічі. */
@Component({
  selector: 'app-my-mentees',
  imports: [TranslocoPipe, UiButton, UiEmptyState, UiPageHeader, UiStatusBadge, KyivDatePipe, CompleteDialog, FormDialog],
  template: `
    <ui-page-header [title]="'onboarding.mentees.title' | transloco" [subtitle]="'onboarding.mentees.subtitle' | transloco" />
    @if (!features.cabinetOn()) {
      <ui-empty-state icon="info" [title]="'onboarding.off.title' | transloco" [description]="'onboarding.my.off' | transloco" />
    } @else {
      @for (m of mentees(); track m.caseId) {
        <section class="card mentee" [attr.data-test]="'mentee'">
          <div class="row">
            <h2 class="grow">{{ m.newcomerName }} <span class="ui-mute">· {{ m.positionName }}, {{ m.departmentName }}</span></h2>
            <ui-status-badge [tone]="caseTone(m.status)">{{ 'onboarding.status.' + m.status | transloco }}</ui-status-badge>
            @if (m.dayNumber !== null) { <span class="chip">{{ 'onboarding.mentees.day' | transloco: { day: m.dayNumber } }}</span> }
          </div>
          <dl>
            <dt>{{ 'onboarding.case.startDate' | transloco }}</dt><dd class="ui-mono">{{ m.startDate ? (m.startDate | kyivDate) : '—' }}</dd>
            <dt>{{ 'onboarding.case.workEmail' | transloco }}</dt><dd>{{ m.workEmail || '—' }}</dd>
            <dt>{{ 'onboarding.mentees.plan' | transloco }}</dt><dd>{{ m.tasksDone }} / {{ m.tasksTotal }}</dd>
          </dl>
          <div class="cols">
            <div>
              <h3>{{ 'onboarding.mentees.myTasks' | transloco }}</h3>
              @for (t of m.myTasks; track t.taskId) {
                <div class="line"><span class="grow">{{ t.title }}@if (t.dueDate) { <span class="ui-mute"> · <span class="ui-mono">{{ t.dueDate | kyivDate }}</span></span> }</span>
                  <ui-status-badge [tone]="taskTone(t.status)">{{ 'onboarding.taskStatus.' + t.status | transloco }}</ui-status-badge>
                  @if (t.status === 'open') { <button uiButton size="sm" variant="primary" type="button" (click)="completing.set(t)" data-test="mentee-complete">{{ 'onboarding.task.complete' | transloco }}</button> }
                </div>
              } @empty { <p class="ui-mute">{{ 'onboarding.mentees.noTasks' | transloco }}</p> }
              @if (m.forms.length) {
                <h3>{{ 'onboarding.mentees.forms' | transloco }}</h3>
                @for (f of m.forms; track f.checkpointId + f.formCode) {
                  <div class="line"><span class="grow">{{ 'onboarding.forms.' + f.formCode | transloco }}</span>
                    @if (f.submitted) { <ui-status-badge tone="ok">{{ 'onboarding.my.submitted' | transloco }}</ui-status-badge> }
                    @else { <button uiButton size="sm" type="button" (click)="filling.set(f)" data-test="mentee-fill">{{ 'onboarding.my.fill' | transloco }}</button> }
                  </div>
                }
              }
            </div>
            <div>
              <h3>{{ 'onboarding.checkpoints.title' | transloco }}</h3>
              @for (c of m.checkpoints; track c.id) {
                <div class="line"><span class="grow"><strong>{{ 'onboarding.checkpoints.day' | transloco: { day: c.day } }}</strong>&ngsp;<span class="ui-mute">{{ c.title }} · <span class="ui-mono">{{ c.dueDate | kyivDate }}</span></span></span>
                  <ui-status-badge [tone]="cpTone(c)">{{ 'onboarding.checkpointStatus.' + c.status | transloco }}</ui-status-badge>
                  @if (c.meetingWith === 'mentor' && !c.meetingHeldAt && c.status !== 'scheduled') {
                    <button uiButton size="sm" type="button" (click)="held(c)" data-test="mentee-held">{{ 'onboarding.checkpoints.markHeld' | transloco }}</button>
                  }
                </div>
              } @empty { <p class="ui-mute">{{ 'onboarding.checkpoints.empty' | transloco }}</p> }
            </div>
          </div>
        </section>
      } @empty {
        @if (loaded()) { <ui-empty-state icon="users" [title]="'onboarding.mentees.empty' | transloco" [description]="'onboarding.mentees.emptyText' | transloco" /> }
      }
    }
    @if (completing(); as t) {
      <app-complete-dialog [taskId]="t.taskId" [title]="t.title" [category]="t.category" [documentRequired]="t.documentRequired" (done)="onChanged('onboarding.task.completed')" (closed)="completing.set(null)" />
    }
    @if (filling(); as f) {
      <app-form-dialog [checkpointId]="f.checkpointId" [formCode]="f.formCode" (submitted)="onChanged('onboarding.form.done')" (closed)="filling.set(null)" />
    }
  `,
  styles: `${ONBOARDING_STYLES}
    :host { display: block; max-width: 1200px; }
    .mentee { margin-bottom: 16px; }
    .cols { display: grid; grid-template-columns: 1fr 1fr; gap: 20px; }
    .line { display: flex; gap: 8px; align-items: center; padding: 5px 0; border-top: 1px solid var(--ui-line); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyMentees implements OnInit {
  private readonly api = inject(OnboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  protected readonly features = inject(OnboardingFeatures);

  protected readonly mentees = signal<MenteeDto[]>([]);
  protected readonly loaded = signal(false);
  protected readonly completing = signal<QueueTaskDto | null>(null);
  protected readonly filling = signal<MyFormTodoDto | null>(null);
  protected readonly caseTone = (s: string) => CASE_STATUS_TONE[s] ?? 'neutral';
  protected readonly taskTone = (s: string) => TASK_STATUS_TONE[s] ?? 'neutral';
  protected readonly cpTone = (c: CheckpointDto) => CHECKPOINT_TONE[c.status] ?? 'neutral';

  ngOnInit(): void {
    void this.features.load();
    this.load();
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
  }

  private load(): void {
    this.api.listMyMentees({}).subscribe({ next: (m) => { this.mentees.set(m); this.loaded.set(true); }, error: () => this.loaded.set(true) });
  }

  protected held(c: CheckpointDto): void {
    this.api.markOnboardingMeeting({ id: c.id, body: { heldAt: new Date().toISOString(), comment: null } }).subscribe(() => {
      this.toast.success(this.i18n.translate('onboarding.checkpoints.heldDone'));
      this.load();
    });
  }

  protected onChanged(doneKey: string): void {
    this.completing.set(null);
    this.filling.set(null);
    this.toast.success(this.i18n.translate(doneKey));
    this.load();
  }
}
