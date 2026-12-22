import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, ReserveNominationDto } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiDateInput, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { PlanCreate, addMonths } from '../idp/plan-create';
import { DEV_STYLES, DevErrors, DevLookups, LoadProblem, PickOption, loadProblem, quiet, today } from '../team/dev-common';
import { EntityPicker } from '../team/entity-picker';
import { READINESS, READINESS_TONES } from './nominate-drawer';

/** Номінація: готовність, обґрунтування, перегляди, наставник, закриття. Тексти й наставника сервер віддає лише тим, хто веде резерв. */
@Component({
  selector: 'app-nomination-panel',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, HasPermissionDirective, UiDrawer, UiDialog, UiButton, UiFormField, UiDateInput, UiStatusBadge, UiEmptyState, EntityPicker, PlanCreate],
  template: `
    <ui-drawer [title]="data()?.person?.fullName ?? ('devTeam.nomination.title' | transloco)" [subtitle]="data()?.person?.positionName ?? null" (closed)="closed.emit()">
      @if (problem(); as p) {
        <ui-empty-state icon="alert" [title]="'devTeam.load.' + (p === 'off' ? 'off' : p) | transloco" [attr.data-test]="'nomination-' + p">
          @if (p === 'failed') { <button uiButton type="button" (click)="load()">{{ 'devTeam.retry' | transloco }}</button> }</ui-empty-state>
      } @else if (data(); as n) {
        <dl class="facts" data-test="nomination-facts">
          <dt>{{ 'devTeam.key.one' | transloco }}</dt><dd>@if (n.canManage && linkPosition()) { <a [routerLink]="['/development/reserve/key-positions', n.keyPositionId]">{{ n.positionName }}, {{ n.keyPositionDepartmentName }}</a> } @else { {{ n.positionName }}, {{ n.keyPositionDepartmentName }} }</dd>
          <dt>{{ 'devTeam.nomination.readiness' | transloco }}</dt><dd><ui-status-badge [tone]="tones[n.readiness] ?? 'neutral'">{{ 'devTeam.readiness.' + n.readiness | transloco }}</ui-status-badge></dd>
          @if (n.status === 'active') { <dt>{{ 'devTeam.nomination.next' | transloco }}</dt><dd [class.bad]="n.reviewOverdue">{{ n.nextReviewOn | kyivDate }}</dd> }
          @else { <dt>{{ 'devTeam.nomination.closed' | transloco }}</dt><dd>{{ n.closedAt | kyivDate }}@if (n.closedReason) {, {{ 'devTeam.nomination.reason.' + n.closedReason | transloco }} }</dd> }
          <dt>{{ 'devTeam.nomination.learning' | transloco }}</dt><dd>{{ 'devTeam.nomination.learningText' | transloco: { done: n.learning.completedYear, overdue: n.learning.overdue } }}</dd>
          <dt>{{ 'devTeam.plan.title' | transloco }}</dt><dd>@if (n.idp; as i) { {{ 'devTeam.progress' | transloco: { done: i.done, total: i.total } }} } @else { {{ 'devTeam.nomination.noPlan' | transloco }} }</dd>
          @if (n.canManage) { <dt>{{ 'devTeam.nomination.mentor' | transloco }}</dt><dd data-test="mentor">{{ n.mentor?.fullName ?? ('devTeam.nomination.noMentor' | transloco) }}</dd> }
        </dl>
        @if (n.justification) { <h3>{{ 'devTeam.nomination.justification' | transloco }}</h3><p class="text" data-test="nomination-why">{{ n.justification }}</p> }
        @if (n.closeComment) { <h3>{{ 'devTeam.nomination.closeComment' | transloco }}</h3><p class="text">{{ n.closeComment }}</p> }
        @if (n.reviews?.length) {
          <h3>{{ 'devTeam.nomination.history' | transloco }}</h3>
          <ul class="list">
            @for (r of n.reviews; track r.id) {
              <li><div class="grow"><span>{{ 'devTeam.readiness.' + r.readiness | transloco }}</span>@if (r.comment) { <span class="text">{{ r.comment }}</span> }<span class="ui-mute">{{ r.reviewedOn | kyivDate }}@if (r.byUserName) {, {{ r.byUserName }} }</span></div></li>
            }
          </ul>
        }
      } @else { <p class="hint">{{ 'app.loading' | transloco }}</p> }
      @if (editable(); as n) {
          <div uiDrawerActions class="row">
            <button uiButton variant="primary" type="button" (click)="start('review', n)" data-test="do-review">{{ 'devTeam.nomination.review' | transloco }}</button>
            <button uiButton type="button" (click)="start('mentor', n)" data-test="do-mentor">{{ 'devTeam.nomination.setMentor' | transloco }}</button>
            @if (!n.idp) { <button *hasPermission="perms.learningIdpManage" uiButton type="button" (click)="planning.set(true)" data-test="do-plan">{{ 'devTeam.plans.create' | transloco }}</button> }
            <button uiButton variant="ghost" type="button" (click)="start('close', n)" data-test="do-close">{{ 'devTeam.nomination.close' | transloco }}</button>
          </div>
      }
    </ui-drawer>
    @if (data(); as n) {
      @if (planning()) { <app-plan-create [person]="{ id: n.person.personId, label: n.person.fullName }" [nominationId]="n.id" (closed)="planning.set(false)" /> }
      @if (mode() === 'close') {
        <ui-dialog [title]="'devTeam.nomination.closeTitle' | transloco" (closed)="mode.set(null)">
          <p>{{ 'devTeam.nomination.closeText' | transloco: { name: n.person.fullName } }}</p>
          <ui-form-field #c [label]="'devTeam.nomination.comment' | transloco"><textarea [id]="c.controlId" rows="3" maxlength="2000" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="close-comment"></textarea></ui-form-field>
          @if (error()) { <p class="error" role="alert">{{ error() }}</p> }
          <div uiDialogActions class="row">
            <button uiButton variant="ghost" type="button" (click)="mode.set(null)">{{ 'app.back' | transloco }}</button>
            <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="save()" data-test="close-save">{{ 'devTeam.nomination.close' | transloco }}</button>
          </div>
        </ui-dialog>
      } @else if (mode()) {
        <ui-drawer [title]="(mode() === 'review' ? 'devTeam.nomination.review' : 'devTeam.nomination.setMentor') | transloco" [subtitle]="n.person.fullName" [width]="520" (closed)="mode.set(null)">
          <form id="nomination-form" class="form" (submit)="$event.preventDefault(); save()">
            @if (mode() === 'review') {
              <ui-form-field #r [label]="'devTeam.nomination.readiness' | transloco" [required]="true">
                <select [id]="r.controlId" (change)="readiness.set($any($event.target).value)" data-test="review-readiness">
                  @for (x of readinessAll; track x) { <option [value]="x" [selected]="x === readiness()">{{ 'devTeam.readiness.' + x | transloco }}</option> }
                </select>
              </ui-form-field>
              <ui-form-field #c [label]="'devTeam.nomination.comment' | transloco"><textarea [id]="c.controlId" rows="4" maxlength="2000" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="review-comment"></textarea></ui-form-field>
              <ui-form-field #x [label]="'devTeam.nomination.next' | transloco" [hint]="'devTeam.nomination.nextHint' | transloco"><ui-date-input [inputId]="x.controlId" [min]="today" [max]="latest" [value]="next()" (valueChange)="next.set($event)" /></ui-form-field>
            } @else {
              <ui-form-field #m [label]="'devTeam.nomination.mentor' | transloco" [hint]="'devTeam.nomination.mentorHint' | transloco">
                <app-entity-picker [inputId]="m.controlId" [search]="lookups.people" [placeholder]="'devTeam.pick.person' | transloco" [(value)]="mentor" />
              </ui-form-field>
              <p class="hint">{{ 'devTeam.nomination.mentorClear' | transloco }}</p>
            }
            @if (error()) { <p class="error" role="alert" data-test="nomination-error">{{ error() }}</p> }
          </form>
          <div uiDrawerActions class="row">
            <button uiButton variant="primary" type="submit" form="nomination-form" [disabled]="busy()" data-test="nomination-save">{{ 'app.save' | transloco }}</button>
            <button uiButton variant="ghost" type="button" (click)="mode.set(null)">{{ 'app.cancel' | transloco }}</button>
          </div>
        </ui-drawer>
      }
    }
  `,
  styles: [DEV_STYLES, `.text { white-space: pre-line; font-size: 13px; margin: 0; overflow-wrap: anywhere; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NominationPanel {
  readonly nominationId = input.required<string>();
  /** Посилання на посаду зайве, коли панель відкрито з її ж сторінки. */
  readonly linkPosition = input(true);
  readonly closed = output<void>();
  readonly changed = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  private readonly manages = inject(AuthService).hasPermission(PERMISSIONS.learningReserveManage);
  protected readonly lookups = inject(DevLookups);
  protected readonly perms = PERMISSIONS;
  protected readonly tones = READINESS_TONES;
  protected readonly readinessAll = READINESS;
  protected readonly today = today();
  protected readonly latest = addMonths(this.today, 36);
  protected readonly data = signal<ReserveNominationDto | null>(null);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly mode = signal<'review' | 'mentor' | 'close' | null>(null);
  protected readonly planning = signal(false);
  protected readonly readiness = signal('');
  protected readonly comment = signal('');
  protected readonly next = signal('');
  protected readonly mentor = signal<PickOption | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  /** Номінація, яку можна змінювати: чинна, і людина веде резерв цієї посади. */
  protected readonly editable = computed(() => {
    const n = this.data();
    return this.manages && !this.problem() && n?.canManage && n.status === 'active' ? n : null;
  });

  constructor() {
    effect(() => { this.nominationId(); untracked(() => { this.data.set(null); this.mode.set(null); this.planning.set(false); this.load(); }); });
  }

  protected load(): void {
    const id = this.nominationId();
    this.problem.set(null);
    this.api.getReserveNomination({ id }, quiet()).subscribe({
      next: (n) => { if (id === this.nominationId()) this.data.set(n); },
      error: (e: unknown) => { if (id === this.nominationId()) { this.data.set(null); this.problem.set(loadProblem(e)); } },
    });
  }

  protected start(mode: 'review' | 'mentor' | 'close', n: ReserveNominationDto): void {
    this.error.set('');
    this.comment.set('');
    this.next.set('');
    this.readiness.set(n.readiness);
    this.mentor.set(n.mentor ? { id: n.mentor.personId, label: n.mentor.fullName, hint: n.mentor.positionName } : null);
    this.mode.set(mode);
  }

  protected save(): void {
    const n = this.data();
    const mode = this.mode();
    if (!n || !mode || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const { id, version } = n;
    const comment = this.comment().trim() || null;
    const call: Observable<ReserveNominationDto> = mode === 'review'
      ? this.api.reviewReserveNomination({ id, body: { readiness: this.readiness(), comment, nextReviewOn: this.next() || null, version } }, quiet())
      : mode === 'mentor' ? this.api.setReserveNominationMentor({ id, body: { mentorPersonId: this.mentor()?.id ?? null, version } }, quiet())
        : this.api.closeReserveNomination({ id, body: { comment, version } }, quiet());
    call.subscribe({
      next: (x) => { this.busy.set(false); this.mode.set(null); this.data.set(x); this.toast.success(this.i18n.translate(`devTeam.nomination.done.${mode}`)); this.changed.emit(); },
      error: (e: unknown) => {
        this.busy.set(false);
        this.error.set(this.errors.text(e));
        // Свіжа версія підвантажується під формою: введене лишається, повтор уже не перезапише чужу зміну наосліп.
        if (this.errors.isConflict(e)) this.load();
      },
    });
  }
}
