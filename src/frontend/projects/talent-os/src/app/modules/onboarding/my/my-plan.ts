import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CheckpointDto, MyFormTodoDto, MyPlanDto, OnboardingService, QueueTaskDto } from 'api';
import { UiButton, UiEmptyState, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { RealtimeService } from '../../../core/realtime/realtime.service';
import { CHECKPOINT_TONE, ONBOARDING_STYLES, TASK_STATUS_TONE, num, shortTime } from '../common';
import { CompleteDialog } from '../dialogs/complete-dialog';
import { FormDialog } from '../dialogs/form-dialog';
import { OnboardingFeatures } from '../onboarding-features';

/** «Мій план» новачка: ласкаве привітання, що робити далі, мої задачі, контрольні точки, анкети й контакти. */
@Component({
  selector: 'app-my-plan',
  imports: [TranslocoPipe, UiButton, UiEmptyState, UiIcon, UiPageHeader, UiStatusBadge, KyivDatePipe, CompleteDialog, FormDialog],
  template: `
    @if (!features.cabinetOn()) {
      <ui-page-header [title]="'onboarding.my.title' | transloco" />
      <ui-empty-state icon="info" [title]="'onboarding.off.title' | transloco" [description]="'onboarding.my.off' | transloco" />
    } @else if (loaded() && plan(); as p) {
      @if (!p.hasPlan) {
        <ui-page-header [title]="'onboarding.my.title' | transloco" />
        <ui-empty-state icon="clipboard-list" [title]="'onboarding.my.noPlan' | transloco" [description]="'onboarding.my.noPlanText' | transloco" />
      } @else {
        <section class="hero" data-test="hero">
          <div>
            <h1>{{ 'onboarding.my.welcome' | transloco: { position: p.positionName ?? '' } }}</h1>
            <p class="lead">{{ lead(p) }}</p>
            <div class="facts">
              @if (p.startDate) { <span><ui-icon name="calendar" [size]="14" /> {{ 'onboarding.my.firstDay' | transloco }}: <b class="ui-mono">{{ p.startDate | kyivDate }}</b>@if (p.firstDayTime) {{{ ', ' + shortTime(p.firstDayTime) }}}</span> }
              @if (p.workAddress) { <span>{{ 'onboarding.my.address' | transloco }}: <b>{{ p.workAddress }}</b></span> }
              @if (p.meetBy) { <span>{{ 'onboarding.my.meetBy' | transloco }}: <b>{{ p.meetBy }}</b></span> }
            </div>
          </div>
          @if (p.dayNumber !== null) {
            <div class="day" data-test="my-day"><span class="n">{{ p.dayNumber }}</span><span class="ui-mute">{{ 'onboarding.my.dayOf' | transloco: { total: totalDays(p) } }}</span></div>
          }
        </section>

        @if (p.decisionResult) {
          <p class="notice" data-test="my-decision"><ui-icon name="info" [size]="14" /> {{ 'onboarding.my.decision.' + p.decisionResult | transloco }}
            @if (p.newEndDate) { {{ 'onboarding.my.newEnd' | transloco }} <b class="ui-mono">{{ p.newEndDate | kyivDate }}</b>. }</p>
        }

        <div class="cols">
          <div class="stack">
            <section class="card" data-test="my-tasks">
              <h2>{{ 'onboarding.my.tasks' | transloco }}</h2>
              @for (t of p.tasks; track t.taskId) {
                <article class="task" [attr.data-status]="t.status">
                  <div class="grow">
                    <strong>{{ t.title }}</strong>
                    @if (t.description) { <div class="ui-mute">{{ t.description }}</div> }
                    @if (t.dueDate) { <div class="ui-mute small">{{ 'onboarding.task.due' | transloco }} <span class="ui-mono">{{ t.dueDate | kyivDate }}</span></div> }
                  </div>
                  @if (t.overdue) { <ui-status-badge tone="bad">{{ 'onboarding.overdue' | transloco }}</ui-status-badge> }
                  <ui-status-badge [tone]="taskTone(t.status)">{{ 'onboarding.taskStatus.' + t.status | transloco }}</ui-status-badge>
                  @if (t.status === 'open') {
                    <button uiButton size="sm" variant="primary" type="button" (click)="completing.set(t)" data-test="my-complete">{{ 'onboarding.task.complete' | transloco }}</button>
                  }
                </article>
              } @empty { <p class="ui-mute">{{ 'onboarding.my.noTasks' | transloco }}</p> }
            </section>

            @if (features.probationOn()) {
              <section class="card" data-test="my-forms">
                <h2>{{ 'onboarding.my.forms' | transloco }}</h2>
                @if (p.paperMode) { <p class="notice">{{ 'onboarding.my.paper' | transloco }}</p> }
                @for (f of p.forms; track f.checkpointId + f.formCode) {
                  <article class="task">
                    <div class="grow"><strong>{{ 'onboarding.forms.' + f.formCode | transloco }}</strong>
                      <div class="ui-mute small">{{ 'onboarding.my.formDue' | transloco }} <span class="ui-mono">{{ f.dueDate | kyivDate }}</span></div></div>
                    @if (f.submitted) { <ui-status-badge tone="ok">{{ 'onboarding.my.submitted' | transloco }}</ui-status-badge> }
                    @else if (!p.paperMode) { <button uiButton size="sm" variant="primary" type="button" (click)="filling.set(f)" [attr.data-test]="'my-fill-' + f.formCode">{{ 'onboarding.my.fill' | transloco }}</button> }
                  </article>
                } @empty { <p class="ui-mute">{{ 'onboarding.my.noForms' | transloco }}</p> }
              </section>
            }
          </div>

          <div class="stack">
            @if (features.probationOn()) {
              <section class="card" data-test="my-checkpoints">
                <h2>{{ 'onboarding.checkpoints.title' | transloco }}</h2>
                @for (c of p.checkpoints; track c.id) {
                  <div class="cp">
                    <div><strong>{{ 'onboarding.checkpoints.day' | transloco: { day: c.day } }}</strong>&ngsp;<span class="ui-mute">{{ c.title }}</span>
                      <div class="ui-mono ui-mute small">{{ c.dueDate | kyivDate }}</div></div>
                    <ui-status-badge [tone]="cpTone(c)">{{ 'onboarding.checkpointStatus.' + c.status | transloco }}</ui-status-badge>
                  </div>
                } @empty { <p class="ui-mute">{{ 'onboarding.checkpoints.empty' | transloco }}</p> }
              </section>
            }
            <section class="card" data-test="my-contacts">
              <h2>{{ 'onboarding.my.contacts' | transloco }}</h2>
              @for (c of p.contacts; track c.role) {
                <div class="contact"><span class="ui-mute">{{ 'onboarding.contactRole.' + c.role | transloco }}</span><strong>{{ c.name }}</strong>
                  @if (c.email) { <a [href]="'mailto:' + c.email">{{ c.email }}</a> }</div>
              } @empty { <p class="ui-mute">{{ 'onboarding.my.noContacts' | transloco }}</p> }
            </section>
          </div>
        </div>
      }
    }

    @if (completing(); as t) {
      <app-complete-dialog [taskId]="t.taskId" [title]="t.title" [category]="t.category" [documentRequired]="t.documentRequired" [ownCase]="true" (done)="onChanged('onboarding.task.completed')" (closed)="completing.set(null)" />
    }
    @if (filling(); as f) {
      <app-form-dialog [checkpointId]="f.checkpointId" [formCode]="f.formCode" (submitted)="onChanged('onboarding.form.done')" (closed)="filling.set(null)" />
    }
  `,
  styles: `${ONBOARDING_STYLES}
    :host { display: block; max-width: 1200px; }
    .hero { display: flex; justify-content: space-between; gap: 24px; align-items: center; background: linear-gradient(135deg, var(--ui-acc-2), var(--ui-bg)); border: 1px solid var(--ui-acc-3); border-radius: var(--ui-r-2); padding: 22px 26px; margin-bottom: 16px; }
    .hero h1 { font-size: 22px; font-weight: 600; letter-spacing: -0.01em; margin: 0 0 4px; }
    .lead { margin: 0 0 12px; color: var(--ui-ink-2); font-size: 14px; }
    .facts { display: flex; gap: 20px; flex-wrap: wrap; font-size: 13px; }
    .facts span { display: inline-flex; gap: 6px; align-items: center; }
    .day { text-align: center; display: flex; flex-direction: column; min-width: 110px; }
    .day .n { font-size: 40px; font-weight: 700; color: var(--ui-acc); line-height: 1; }
    .cols { display: grid; grid-template-columns: 3fr 2fr; gap: 16px; align-items: start; }
    .task { display: flex; gap: 10px; align-items: center; padding: 8px 0; border-top: 1px solid var(--ui-line); }
    .task:first-of-type { border-top: 0; }
    .cp { display: flex; justify-content: space-between; gap: 10px; padding: 6px 0; border-top: 1px solid var(--ui-line); }
    .cp:first-of-type { border-top: 0; }
    .contact { display: flex; flex-direction: column; padding: 6px 0; border-top: 1px solid var(--ui-line); }
    .contact:first-of-type { border-top: 0; }
    .small { font-size: 12px; }
    .notice { margin-bottom: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyPlan implements OnInit {
  private readonly api = inject(OnboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);
  protected readonly features = inject(OnboardingFeatures);

  protected readonly plan = signal<MyPlanDto | null>(null);
  protected readonly loaded = signal(false);
  protected readonly completing = signal<QueueTaskDto | null>(null);
  protected readonly filling = signal<MyFormTodoDto | null>(null);
  protected readonly shortTime = shortTime;
  protected readonly taskTone = (s: string) => TASK_STATUS_TONE[s] ?? 'neutral';
  protected readonly cpTone = (c: CheckpointDto) => CHECKPOINT_TONE[c.status] ?? 'neutral';
  protected readonly totalDays = (p: MyPlanDto) => num(p.probationEndDate ? daysBetween(p.startDate, p.probationEndDate) : 90);
  protected readonly hasPlan = computed(() => this.plan()?.hasPlan ?? false);

  ngOnInit(): void {
    void this.features.load();
    this.load();
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
  }

  private load(): void {
    this.api.getMyOnboardingPlan({}).subscribe({
      next: (p) => { this.plan.set(p); this.loaded.set(true); },
      error: (e: unknown) => { this.loaded.set(true); if (e instanceof HttpErrorResponse && e.status === 404) void this.features.refresh(); },
    });
  }

  /** Підбадьорливий текст за станом справи. */
  protected lead(p: MyPlanDto): string {
    const key = p.status === 'preboarding' ? 'onboarding.my.leadPre' : p.status === 'completed' ? 'onboarding.my.leadDone' : 'onboarding.my.leadProbation';
    return this.i18n.translate(key);
  }

  protected onChanged(doneKey: string): void {
    this.completing.set(null);
    this.filling.set(null);
    this.toast.success(this.i18n.translate(doneKey));
    this.load();
  }
}

function daysBetween(start: string | null, end: string): number {
  if (!start) return 90;
  return Math.round((Date.parse(`${end}T00:00:00Z`) - Date.parse(`${start}T00:00:00Z`)) / 86_400_000) + 1;
}
