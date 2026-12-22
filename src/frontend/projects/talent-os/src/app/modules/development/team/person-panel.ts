import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningAssignmentDto, LearningPersonDto } from 'api';
import { UiBadgeTone, UiButton, UiDialog, UiDrawer, UiEmptyState, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { PlanCreate } from '../idp/plan-create';
import { DEV_STYLES, DevErrors, LoadProblem, PickOption, loadProblem, problemOf, quiet } from './dev-common';
import { RecommendDrawer } from './recommend-drawer';

const TONES: Record<string, UiBadgeTone> = { overdue: 'bad', in_progress: 'accent', completed: 'ok' };

/** Навчання одного працівника: чинні курси, пройдене, рекомендація й перехід до плану розвитку. */
@Component({
  selector: 'app-person-panel',
  imports: [TranslocoPipe, KyivDatePipe, HasPermissionDirective, UiDrawer, UiDialog, UiButton, UiStatusBadge, UiEmptyState, RecommendDrawer, PlanCreate],
  template: `
    <ui-drawer [title]="data()?.fullName ?? ('devTeam.person.title' | transloco)" [subtitle]="subtitle()" (closed)="closed.emit()">
      @if (problem(); as p) {
        <ui-empty-state icon="alert" [title]="'devTeam.load.' + p | transloco" data-test="person-problem"><button uiButton type="button" (click)="load()">{{ 'devTeam.retry' | transloco }}</button></ui-empty-state>
      } @else if (data(); as d) {
        <h3>{{ 'devTeam.person.active' | transloco }}</h3>
        <ul class="list" data-test="person-active">
          @for (a of active(); track a.id) {
            <li><div class="grow"><span>{{ a.courseTitle }}</span>
                <span class="ui-mute">{{ 'devTeam.person.kind.' + a.kind | transloco }}@if (a.dueOn) {, {{ 'devTeam.until' | transloco }} {{ a.dueOn | kyivDate }} }</span></div>
              <ui-status-badge [tone]="tone(a.displayStatus)">{{ 'development.mine.ast.' + a.displayStatus | transloco }}</ui-status-badge>
              @if (a.kind === 'recommended' && a.assignmentSource === 'team') {
                <button *hasPermission="perms.learningAssignTeam" uiButton size="sm" variant="ghost" type="button" (click)="cancelling.set(a)" data-test="rec-cancel">{{ 'devTeam.person.withdraw' | transloco }}</button>
              }
            </li>
          } @empty { <li class="ui-mute">{{ 'devTeam.person.noActive' | transloco }}</li> }
        </ul>
        <h3>{{ 'devTeam.person.completed' | transloco }}</h3>
        <ul class="list" data-test="person-completed">
          @for (c of d.completions; track c.id) {
            <li><span class="grow">{{ c.courseTitle }}</span>@if (c.score !== null) { <span class="ui-mute">{{ 'devTeam.person.score' | transloco: { n: c.score } }}</span> }<span>{{ c.completedOn | kyivDate }}</span></li>
          } @empty { <li class="ui-mute">{{ 'devTeam.person.noCompleted' | transloco }}</li> }
        </ul>
      } @else { <p class="hint">{{ 'app.loading' | transloco }}</p> }
      @if (data()) {
        <div uiDrawerActions class="row">
          <button *hasPermission="perms.learningAssignTeam" uiButton variant="primary" type="button" (click)="recommending.set(true)" data-test="person-recommend">{{ 'devTeam.recommend.title' | transloco }}</button>
          <button *hasPermission="perms.learningIdpManage" uiButton type="button" (click)="planning.set(true)" data-test="person-plan">{{ 'devTeam.plans.create' | transloco }}</button>
        </div>
      }
    </ui-drawer>
    @if (recommending()) { <app-recommend-drawer [people]="[option()]" (closed)="recommending.set(false)" (saved)="recommending.set(false); refresh()" /> }
    @if (planning()) { <app-plan-create [person]="option()" (closed)="planning.set(false)" /> }
    @if (cancelling(); as a) {
      <ui-dialog [title]="'devTeam.person.withdrawTitle' | transloco" (closed)="cancelling.set(null)">
        <p>{{ 'devTeam.person.withdrawText' | transloco: { course: a.courseTitle } }}</p>
        <div uiDialogActions class="row">
          <button uiButton variant="ghost" type="button" (click)="cancelling.set(null)">{{ 'app.back' | transloco }}</button>
          <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="withdraw(a)" data-test="rec-cancel-confirm">{{ 'devTeam.person.withdraw' | transloco }}</button>
        </div>
      </ui-dialog>
    }
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PersonPanel {
  readonly personId = input.required<string>();
  readonly closed = output<void>();
  readonly changed = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  protected readonly perms = PERMISSIONS;
  protected readonly data = signal<LearningPersonDto | null>(null);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly recommending = signal(false);
  protected readonly planning = signal(false);
  protected readonly cancelling = signal<LearningAssignmentDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly active = computed(() => (this.data()?.assignments ?? []).filter((a) => a.status === 'assigned' || a.status === 'in_progress'));
  protected readonly subtitle = computed(() => [this.data()?.positionName, this.data()?.departmentName].filter(Boolean).join(', '));
  protected readonly option = computed<PickOption>(() => ({ id: this.personId(), label: this.data()?.fullName ?? '' }));

  constructor() {
    effect(() => { this.personId(); untracked(() => { this.data.set(null); this.load(); }); });
  }

  protected tone(s: string): UiBadgeTone { return TONES[s] ?? 'neutral'; }

  protected load(): void {
    const personId = this.personId();
    this.problem.set(null);
    this.api.getLearningPerson({ personId }, quiet()).subscribe({
      next: (d) => { if (personId === this.personId()) this.data.set(d); },
      error: (e: unknown) => { if (personId === this.personId()) this.problem.set(loadProblem(e)); },
    });
  }

  protected refresh(): void { this.load(); this.changed.emit(); }

  protected withdraw(a: LearningAssignmentDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.cancelLearningRecommendation({ assignmentId: a.id }, quiet()).subscribe({
      next: () => { this.settle(); this.toast.success(this.i18n.translate('devTeam.person.withdrawn')); },
      error: (e: unknown) => {
        this.settle();
        // Сервер не каже, хто рекомендував: чужу рекомендацію він «не знаходить».
        if (problemOf(e).code === 'assignment_not_found') this.toast.error(this.i18n.translate('devTeam.person.notYours')); else this.errors.show(e);
      },
    });
  }

  private settle(): void { this.busy.set(false); this.cancelling.set(null); this.refresh(); }
}
