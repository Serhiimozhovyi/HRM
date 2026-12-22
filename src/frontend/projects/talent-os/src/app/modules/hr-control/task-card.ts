import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrControlService, HrControlTaskCardDto, MilitaryService } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiEmptyState, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { RealtimeService } from '../../core/realtime/realtime.service';
import { ActionChoice, ControlActionDialog } from './action-dialog';
import { CONTROL_STYLES, STAGES, TASK_TONE, num, quiet, stepState, thresholdsOf } from './control-common';

type Dialog = 'resolve' | 'dismiss';

/**
 * Картка задачі (`/hr-control/tasks/:id` і `/military/tasks/:id`): суб'єкт, знахідка, повідомлення за строком, історія й примітка. Дії
 * («Взяти», «Етап», «Опрацьовано», «Не помилка», «Відкрити знову») показуються за `actions` з відповіді; версія йде в тілі запиту.
 */
@Component({
  selector: 'app-control-task-card',
  imports: [RouterLink, TranslocoPipe, UiButton, UiEmptyState, UiStatusBadge, KyivDatePipe, ControlActionDialog],
  template: `
    @if (notFound()) {
      <ui-empty-state icon="info" [title]="'hrControl.task.notFound' | transloco" [description]="'hrControl.task.notFoundText' | transloco" data-test="task-not-found">
        <a uiButton [routerLink]="back()">{{ 'hrControl.task.back' | transloco }}</a>
      </ui-empty-state>
    } @else if (card(); as c) {
      <header class="head">
        <div class="grow">
          <div class="crumbs"><a [routerLink]="back()">{{ (military() ? 'military.title' : 'hrControl.title') | transloco }}</a></div>
          <h1 data-test="task-title">{{ c.task.kindName }}</h1>
          <p class="sub">
            @if (c.task.personName) { {{ c.task.personName }} · {{ c.task.positionName }} · }{{ c.task.departmentName ?? '—' }}
          </p>
        </div>
        <ui-status-badge [tone]="tone()" data-test="task-status">{{ 'hrControl.taskStatus.' + c.task.status | transloco }}</ui-status-badge>
        @if (c.task.stage) { <span class="chip" data-test="task-stage">{{ 'hrControl.stages.' + c.task.stage | transloco }}</span> }
      </header>

      <div class="row actions" data-test="task-actions">
        @if (c.actions.canClaim && !c.task.assigneeUserId) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="claim()" data-test="act-claim">{{ 'hrControl.actions.claim' | transloco }}</button> }
        @if (c.actions.canStage) {
          @for (s of stages; track s) {
            @if (s !== c.task.stage) { <button uiButton type="button" [disabled]="busy()" (click)="stage(s)" [attr.data-test]="'act-stage-' + s">{{ 'hrControl.stages.' + s | transloco }}</button> }
          }
        }
        @if (c.actions.canResolve) { <button uiButton [variant]="c.actions.canClaim && !c.task.assigneeUserId ? 'secondary' : 'primary'" type="button" [disabled]="busy()" (click)="dialog.set('resolve')" data-test="act-resolve">{{ 'hrControl.actions.resolve' | transloco }}</button> }
        @if (c.actions.canDismiss) { <button uiButton type="button" [disabled]="busy()" (click)="dialog.set('dismiss')" data-test="act-dismiss">{{ 'hrControl.actions.dismiss' | transloco }}</button> }
        @if (c.actions.canReopen) { <button uiButton type="button" [disabled]="busy()" (click)="reopen()" data-test="act-reopen">{{ 'hrControl.actions.reopen' | transloco }}</button> }
      </div>

      <div class="grid2">
        <section class="card">
          <h2>{{ 'hrControl.task.subject' | transloco }}</h2>
          <dl data-test="task-details">
            <dt>{{ 'hrControl.task.person' | transloco }}</dt><dd>{{ c.task.personName ?? '—' }}</dd>
            <dt>{{ 'hrControl.task.position' | transloco }}</dt><dd>{{ c.task.positionName ?? '—' }}</dd>
            <dt>{{ 'hrControl.task.department' | transloco }}</dt><dd>{{ c.task.departmentName ?? '—' }}</dd>
            <dt>{{ 'hrControl.task.assignee' | transloco }}</dt><dd>{{ c.task.assigneeName ?? '—' }}</dd>
          </dl>
        </section>
        <section class="card">
          <h2>{{ 'hrControl.task.finding' | transloco }}</h2>
          <dl data-test="task-finding">
            <dt>{{ 'hrControl.task.kind' | transloco }}</dt><dd>{{ c.task.kindName }}</dd>
            @if (c.deadlineDueOn) { <dt>{{ 'hrControl.task.deadlineDue' | transloco }}</dt><dd class="ui-mono">{{ c.deadlineDueOn | kyivDate }}</dd> }
            <dt>{{ 'hrControl.task.due' | transloco }}</dt><dd class="ui-mono">{{ c.task.dueOn ? (c.task.dueOn | kyivDate) : '—' }}</dd>
            <dt>{{ 'hrControl.task.firstSeen' | transloco }}</dt><dd class="ui-mono">{{ c.task.firstSeenOn | kyivDate }}</dd>
            <dt>{{ 'hrControl.task.lastSeen' | transloco }}</dt><dd class="ui-mono">{{ c.task.lastSeenOn | kyivDate }}</dd>
            @if (c.task.resolution) { <dt>{{ 'hrControl.task.resolution' | transloco }}</dt><dd data-test="task-resolution">{{ 'hrControl.resolutions.' + c.task.resolution | transloco }}</dd> }
          </dl>
          @if (c.steps.length > 0) {
            <div data-test="task-steps">
              <div class="mute small">{{ 'hrControl.task.steps' | transloco }}</div>
              <span class="chips">
                @for (th of thresholds(); track th) {
                  <span class="chip" [class.ok]="state(th) === 'sent'" [class.pending]="state(th) === 'pending'">{{ th }} · {{ 'hrControl.stepState.' + state(th) | transloco }}</span>
                }
              </span>
              @if (c.managerNotified !== null) {
                <p class="mute small">{{ (c.managerNotified ? 'hrControl.managerNotified' : 'hrControl.managerNotNotified') | transloco }}</p>
              }
            </div>
          }
        </section>
      </div>

      <div class="grid2">
        <section class="card">
          <h2>{{ 'hrControl.task.history' | transloco }}</h2>
          @if (c.history.length === 0) { <p class="mute">{{ 'hrControl.task.noHistory' | transloco }}</p> } @else {
            <ul class="timeline" data-test="task-history">
              @for (h of c.history; track $index) {
                <li><time class="ui-mono">{{ h.at | kyivDate: true }}</time>
                  <span>{{ 'hrControl.events.' + h.kind | transloco }}@if (h.code) {{{ ': ' + codeLabel(h.kind, h.code) }}}@if (h.actorName) { <span class="mute"> · {{ h.actorName }}</span> }</span></li>
              }
            </ul>
          }
        </section>
        <section class="card">
          <h2>{{ 'hrControl.task.note' | transloco }}</h2>
          @if (c.note) { <p data-test="task-note" style="white-space: pre-wrap; margin: 0">{{ c.note }}</p> } @else { <p class="mute">{{ 'hrControl.task.noNote' | transloco }}</p> }
        </section>
      </div>

      @if (dialog() === 'resolve') {
        <app-control-action-dialog [title]="'hrControl.actions.resolveTitle' | transloco" [label]="'hrControl.actions.resolution' | transloco"
                                   [options]="c.actions.resolutions" (confirmed)="resolve($event)" (closed)="dialog.set(null)" />
      }
      @if (dialog() === 'dismiss') {
        <app-control-action-dialog [title]="'hrControl.actions.dismissTitle' | transloco" [label]="'hrControl.actions.reason' | transloco"
                                   [options]="c.actions.dismissReasons" (confirmed)="dismiss($event)" (closed)="dialog.set(null)" />
      }
    }
  `,
  styles: `${CONTROL_STYLES} .actions { margin-bottom: 14px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ControlTaskCard implements OnInit {
  readonly id = input.required<string>();
  /** Маршрут `/military/tasks/:id` (дані із routes). */
  readonly military = input(false);

  private readonly control = inject(HrControlService);
  private readonly militaryApi = inject(MilitaryService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly realtime = inject(RealtimeService);

  protected readonly stages = STAGES;
  protected readonly card = signal<HrControlTaskCardDto | null>(null);
  protected readonly notFound = signal(false);
  protected readonly busy = signal(false);
  protected readonly dialog = signal<Dialog | null>(null);
  protected readonly back = computed(() => (this.military() ? '/military' : '/hr-control'));
  protected readonly tone = computed(() => TASK_TONE[this.card()?.task.status ?? ''] ?? 'neutral');
  protected readonly thresholds = computed(() => thresholdsOf(this.card()?.steps ?? [], this.military() ? [] : [30, 14, 7]));

  ngOnInit(): void {
    this.load();
    this.realtime.inboxChanged$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.load());
  }

  protected state = (th: number) => stepState(this.card()?.steps ?? [], th);

  /** Код події історії словами: етап бронювання або рішення задачі. */
  protected codeLabel(kind: string, code: string): string {
    const key = `hrControl.${kind === 'staged' ? 'stages' : 'resolutions'}.${code}`;
    const text = this.i18n.translate(key);
    return text === key ? code : text;
  }

  private load(): void {
    const call = this.military() ? this.militaryApi.getMilitaryTask({ id: this.id() }, quiet()) : this.control.getHrControlTask({ id: this.id() }, quiet());
    call.subscribe({
      next: (c) => { this.card.set(c); this.notFound.set(false); },
      error: (e) => { if (e instanceof HttpErrorResponse && (e.status === 404 || e.status === 403)) this.notFound.set(true); },
    });
  }

  private version = () => ({ version: num(this.card()?.version) });

  /** Виконує дію й показує оновлену картку; помилки (409 «вже змінено») показує error-interceptor. */
  private run(call: Observable<HrControlTaskCardDto>, doneKey: string): void {
    this.busy.set(true);
    call.subscribe({
      next: (c) => {
        this.card.set(c);
        this.dialog.set(null);
        this.busy.set(false);
        this.toast.success(this.i18n.translate(doneKey));
      },
      error: () => { this.busy.set(false); this.load(); },
    });
  }

  protected claim(): void {
    const id = this.id();
    const body = this.version();
    this.run(this.military() ? this.militaryApi.claimMilitaryTask({ id, body }) : this.control.claimHrControlTask({ id, body }), 'hrControl.toast.claimed');
  }

  protected stage(stage: string): void {
    this.run(this.militaryApi.stageMilitaryTask({ id: this.id(), body: { stage, ...this.version() } }), 'hrControl.toast.staged');
  }

  protected resolve(choice: ActionChoice): void {
    const body = { resolution: choice.code, note: choice.note || null, ...this.version() };
    const id = this.id();
    this.run(this.military() ? this.militaryApi.resolveMilitaryTask({ id, body }) : this.control.resolveHrControlTask({ id, body }), 'hrControl.toast.resolved');
  }

  protected dismiss(choice: ActionChoice): void {
    this.run(this.control.dismissHrControlTask({ id: this.id(), body: { reason: choice.code, note: choice.note || null, ...this.version() } }), 'hrControl.toast.dismissed');
  }

  protected reopen(): void {
    const id = this.id();
    const body = this.version();
    this.run(this.military() ? this.militaryApi.reopenMilitaryTask({ id, body }) : this.control.reopenHrControlTask({ id, body }), 'hrControl.toast.reopened');
  }
}
