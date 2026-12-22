import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, ReserveKeyPositionDetailDto } from 'api';
import { UiButton, UiDialog, UiEmptyState, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { DEV_STYLES, DevErrors, LoadProblem, loadProblem, quiet } from '../team/dev-common';
import { NominateDrawer, READINESS_TONES } from './nominate-drawer';
import { NominationPanel } from './nomination-panel';

/**
 * Ключова посада з наступниками (`/development/reserve/key-positions/:id`). Чужа область, власна посада й відсутній запис — однаковий 404:
 * екран пояснює їх одними словами й не підказує, що саме сталося.
 */
@Component({
  selector: 'app-key-position-page',
  imports: [TranslocoPipe, RouterLink, KyivDatePipe, HasPermissionDirective, UiPageHeader, UiButton, UiDialog, UiEmptyState, UiStatusBadge, NominateDrawer, NominationPanel],
  template: `
    @if (problem(); as p) {
      <ui-page-header [title]="'devTeam.key.one' | transloco" />
      <ui-empty-state icon="alert" [title]="'devTeam.load.' + p | transloco" [attr.data-test]="'key-' + p">
        @if (p === 'failed') { <button uiButton type="button" (click)="load()">{{ 'devTeam.retry' | transloco }}</button> }
        <a uiButton routerLink="/development/reserve">{{ 'devTeam.key.back' | transloco }}</a>
      </ui-empty-state>
    } @else if (data(); as k) {
      <ui-page-header [title]="k.positionName" [subtitle]="k.departmentName">
        <a routerLink="/development/reserve">{{ 'devTeam.key.back' | transloco }}</a>
        @if (k.canManage && k.status === 'active') {
          <ng-container *hasPermission="perms.learningReserveManage">
            <button uiButton variant="ghost" type="button" (click)="archiving.set(true)" data-test="archive">{{ 'devTeam.key.archive' | transloco }}</button>
            <button uiButton variant="primary" type="button" (click)="nominating.set(true)" data-test="nominate">{{ 'devTeam.nominate.title' | transloco }}</button>
          </ng-container>
        }
      </ui-page-header>
      @if (k.status !== 'active') { <p class="hint" data-test="archived">{{ 'devTeam.key.archived' | transloco }}</p> }
      <dl class="facts">
        <dt>{{ 'devTeam.key.holders' | transloco }}</dt><dd data-test="holders">{{ names(k) || ('devTeam.key.vacant' | transloco) }}</dd>
        <dt>{{ 'devTeam.key.coverage' | transloco }}</dt><dd>{{ 'devTeam.coverage.' + k.coverage | transloco }}</dd>
        @if (k.note) { <dt>{{ 'devTeam.key.note' | transloco }}</dt><dd>{{ k.note }}</dd> }
      </dl>
      <h2>{{ 'devTeam.key.successors' | transloco }}</h2>
      <ul class="list">
        @for (s of k.successorList; track s.nominationId) {
          <li data-test="successor">
            <div class="grow"><button type="button" class="link" (click)="open.set(s.nominationId)" data-test="successor-open">{{ s.person.fullName }}</button>
              <span class="ui-mute">{{ s.person.positionName }}@if (s.mentor) {. {{ 'devTeam.nomination.mentor' | transloco }}: {{ s.mentor.fullName }} }</span></div>
            <ui-status-badge [tone]="tones[s.readiness] ?? 'neutral'">{{ 'devTeam.readiness.' + s.readiness | transloco }}</ui-status-badge>
            <div class="nums"><span>{{ 'devTeam.nomination.learningText' | transloco: { done: s.learning.completedYear, overdue: s.learning.overdue } }}</span>
              <span>{{ 'devTeam.plan.title' | transloco }}: @if (s.idp; as i) { {{ i.done }} / {{ i.total }} } @else { {{ 'devTeam.nomination.noPlan' | transloco }} }</span>
              @if (s.assessment; as a) { <span>{{ 'devTeam.key.assessment' | transloco: { n: a.average, max: a.levels } }}</span> }</div>
            <div class="nums"><span class="ui-mute">{{ 'devTeam.nomination.next' | transloco }}</span><span [class.bad]="s.reviewOverdue">{{ s.nextReviewOn | kyivDate }}</span></div>
          </li>
        } @empty { <li class="ui-mute" data-test="no-successors">{{ 'devTeam.key.noSuccessors' | transloco }}</li> }
      </ul>
      @if (nominating()) { <app-nominate-drawer [keyPositionId]="k.id" [positionName]="k.positionName + ', ' + k.departmentName" (closed)="nominating.set(false)" (saved)="nominating.set(false); load()" /> }
      @if (open(); as id) { <app-nomination-panel [nominationId]="id" [linkPosition]="false" (closed)="open.set(null)" (changed)="load()" /> }
      @if (archiving()) {
        <ui-dialog [title]="'devTeam.key.archiveTitle' | transloco" (closed)="archiving.set(false)">
          <p>{{ (k.successorList.length > 0 ? 'devTeam.key.archiveWithPeople' : 'devTeam.key.archiveText') | transloco: { n: k.successorList.length } }}</p>
          <div uiDialogActions class="row">
            <button uiButton variant="ghost" type="button" (click)="archiving.set(false)">{{ 'app.back' | transloco }}</button>
            <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="archive(k)" data-test="archive-confirm">{{ 'devTeam.key.archive' | transloco }}</button>
          </div>
        </ui-dialog>
      }
    } @else { <p class="hint">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: [DEV_STYLES, `
    .facts { margin-bottom: 16px; }
    h2 { font-size: 15px; font-weight: 600; margin: 0 0 8px; }
    .link { border: 0; background: none; padding: 0; color: var(--ui-acc); font: inherit; font-weight: 500; text-align: left; cursor: pointer; }
    .nums { width: 210px; display: flex; flex-direction: column; font-size: 12px; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class KeyPositionPage {
  /** Параметр маршруту. */
  readonly id = input.required<string>();
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly errors = inject(DevErrors);
  protected readonly perms = PERMISSIONS;
  protected readonly tones = READINESS_TONES;
  protected readonly data = signal<ReserveKeyPositionDetailDto | null>(null);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly nominating = signal(false);
  protected readonly archiving = signal(false);
  protected readonly open = signal<string | null>(null);
  protected readonly busy = signal(false);

  constructor() {
    effect(() => {
      this.id();
      untracked(() => { this.data.set(null); this.open.set(null); this.nominating.set(false); this.archiving.set(false); this.load(); });
    });
  }

  protected names(k: ReserveKeyPositionDetailDto): string { return k.holders.map((h) => h.fullName).join(', '); }

  protected load(): void {
    const id = this.id();
    this.problem.set(null);
    this.api.getReserveKeyPosition({ id }, quiet()).subscribe({
      next: (k) => { if (id === this.id()) this.data.set(k); },
      error: (e: unknown) => { if (id === this.id()) this.problem.set(loadProblem(e)); },
    });
  }

  protected archive(k: ReserveKeyPositionDetailDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.archiveReserveKeyPosition({ id: k.id, body: { version: k.version } }, quiet()).subscribe({
      next: (x) => { this.busy.set(false); this.archiving.set(false); this.data.set(x); this.toast.success(this.i18n.translate('devTeam.key.archiveDone')); },
      error: (e: unknown) => { this.busy.set(false); this.archiving.set(false); this.errors.show(e); this.load(); },
    });
  }
}
