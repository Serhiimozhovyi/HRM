import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, ElementRef, OnInit, inject, signal, viewChild } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychAssessmentCountsDto, PsychAssessmentListItemDto, PsychAssessmentQueueItemDto, PsychologyService } from 'api';
import { UiButton, UiDialog, UiFormField, UiStatusBadge, UiToastService, UiDateInput } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import {
  ACTIVITY_TYPES, CONCLUSION_TONE, CONSENT_SOURCES, assessmentCode, focusLater,
} from './assessment-common';
import { PSYCH_STYLES, kyivToday, num, problemCode, quiet } from './psych-common';

/** Черга психолога й картки служби (F-607, F-701). Без ПІБ і підрозділу: код черги `queueCode`, вакансія, підприємство й код оцінки `PD-0042`. */
@Component({
  selector: 'app-assessment-queue',
  imports: [UiDateInput, ReactiveFormsModule, RouterLink, TranslocoPipe, UiButton, UiDialog, UiFormField, UiStatusBadge, KyivDatePipe],
  template: `
    <h1 #heading tabindex="-1" class="h1">{{ 'psych.assessments.title' | transloco }}</h1>
    <p class="ui-mute small">{{ 'psych.assessments.subtitle' | transloco }}</p>
    @if (off()) {
      <p class="notice" data-test="assessments-off">{{ 'psych.assessments.off' | transloco }}</p>
    } @else {
      @if (counts(); as c) {
        <div class="tiles" data-test="tiles">
          <div class="card"><h3>{{ 'psych.assessments.tiles.awaiting' | transloco }}</h3><div class="kpi" data-test="kpi-awaiting">{{ n(c.awaiting) }}</div></div>
          <div class="card"><h3>{{ 'psych.assessments.tiles.myDrafts' | transloco }}</h3><div class="kpi" data-test="kpi-drafts">{{ n(c.myDrafts) }}</div></div>
          <div class="card"><h3>{{ 'psych.assessments.tiles.finalized' | transloco }}</h3><div class="kpi" data-test="kpi-finalized">{{ n(c.finalizedThisMonth) }}</div></div>
        </div>
      }

      <section class="card" aria-labelledby="queue-h">
        <div class="row"><h2 id="queue-h" class="grow">{{ 'psych.assessments.queue.title' | transloco }}</h2>
          <button uiButton size="sm" type="button" [disabled]="refreshing()" (click)="refresh()" data-test="queue-refresh">{{ 'psych.assessments.queue.refresh' | transloco }}</button>
        </div>
        @if (queue().length) {
          <div class="scroll"><table class="t" data-test="queue-table">
            <thead><tr>
              <th scope="col">{{ 'psych.assessments.queue.app' | transloco }}</th>
              <th scope="col">{{ 'psych.assessments.queue.vacancy' | transloco }}</th>
              <th scope="col">{{ 'psych.assessments.queue.enterprise' | transloco }}</th>
              <th scope="col">{{ 'psych.assessments.queue.days' | transloco }}</th>
              <th scope="col">{{ 'psych.assessments.queue.cards' | transloco }}</th>
              <th scope="col"><span class="ui-sr-only">{{ 'psych.assessments.queue.open' | transloco }}</span></th>
            </tr></thead>
            <tbody>
              @for (q of queue(); track q.applicationId) {
                <tr data-test="queue-row">
                  <td class="ui-mono" data-test="queue-code">{{ q.queueCode }}</td>
                  <td>{{ q.vacancyTitle ?? '—' }}</td>
                  <td>{{ q.enterpriseName ?? '—' }}</td>
                  <td>{{ n(q.daysOnStage) }} @if (q.isOverdue) { <span class="chip" data-test="queue-overdue">{{ 'psych.assessments.queue.overdue' | transloco }}</span> }</td>
                  <td>
                    @for (a of q.assessments; track $index) {
                      @if (a.id) { <a [routerLink]="['/psych/assessments', a.id]" [attr.data-row]="a.id" (click)="ls.opened(a.id)" class="ui-mono">{{ code(a.code) }}</a> } @else { <span class="ui-mono">{{ code(a.code) }}</span> }
                      @for (p of a.procedures; track p.activityType) {
                        &ngsp;<span class="ui-mute small" data-test="queue-procedure">{{ 'psych.assessments.activity.' + p.activityType | transloco }} ({{ 'psych.assessments.status.' + p.status | transloco }})</span>
                      }
                    } @empty { <span class="ui-mute">{{ 'psych.assessments.queue.noCard' | transloco }}</span> }
                  </td>
                  <td>@if (free(q).length) {
                    <button uiButton size="sm" type="button" (click)="startCreate(q)" data-test="queue-create">{{ (q.assessments.length ? 'psych.assessments.queue.add' : 'psych.assessments.queue.create') | transloco }}</button>
                  }</td>
                </tr>
              }
            </tbody>
          </table></div>
        } @else {
          <p class="ui-mute" data-test="queue-empty">{{ 'psych.assessments.queue.empty' | transloco }}</p>
        }
      </section>

      <section class="card" aria-labelledby="list-h" style="margin-top: 16px">
        <h2 id="list-h">{{ 'psych.assessments.list.title' | transloco }}</h2>
        @if (items().length) {
          <div class="scroll"><table class="t" data-test="list-table">
            <thead><tr>
              <th scope="col">{{ 'psych.assessments.code' | transloco }}</th>
              <th scope="col">{{ 'psych.assessments.create.activity' | transloco }}</th>
              <th scope="col">{{ 'psych.assessments.create.heldOn' | transloco }}</th>
              <th scope="col">{{ 'psych.assessments.card.conclusionLegend' | transloco }}</th>
              <th scope="col">{{ 'psych.assessments.list.status' | transloco }}</th>
            </tr></thead>
            <tbody>
              @for (a of items(); track a.id) {
                <tr data-test="list-row">
                  <td><a [routerLink]="['/psych/assessments', a.id]" [attr.data-row]="a.id" (click)="ls.opened(a.id)" class="ui-mono">{{ code(a.code) }}</a>
                    @if (a.isMine) { <span class="chip">{{ 'psych.assessments.list.mine' | transloco }}</span> }</td>
                  <td>@for (p of a.procedures; track p.activityType) { {{ $first ? '' : ', ' }}{{ 'psych.assessments.activity.' + p.activityType | transloco }} }</td>
                  <td>{{ a.heldOn | kyivDate }}</td>
                  <td>@if (a.conclusion) { <ui-status-badge [tone]="tone(a.conclusion)">{{ 'psych.assessments.conclusion.' + a.conclusion | transloco }}</ui-status-badge> } @else { — }</td>
                  <td>{{ 'psych.assessments.status.' + a.status | transloco }}</td>
                </tr>
              }
            </tbody>
          </table></div>
        } @else { <p class="ui-mute" data-test="list-empty">{{ 'psych.assessments.list.empty' | transloco }}</p> }
      </section>
    }

    @if (creating(); as app) {
      <ui-dialog [title]="'psych.assessments.create.title' | transloco: { app: app.queueCode }" [closeLabel]="'app.close' | transloco" (closed)="creating.set(null)">
        <form id="create-form" class="stack" [formGroup]="createForm" (ngSubmit)="create(app.applicationId)" novalidate>
          <fieldset><legend>{{ 'psych.assessments.create.activity' | transloco }}</legend>
            @for (t of free(app); track t) {
              <label class="check"><input type="radio" formControlName="activityType" [value]="t" [attr.data-test]="'activity-' + t" /> {{ 'psych.assessments.activity.' + t | transloco }}</label>
            }
          </fieldset>
          <ui-form-field #ho [label]="'psych.assessments.create.heldOn' | transloco" [required]="true">
            <ui-date-input [inputId]="ho.controlId" formControlName="heldOn" [max]="today" data-test="held-on" />
          </ui-form-field>
          <fieldset><legend>{{ 'psych.assessments.consent.legend' | transloco }}</legend>
            @for (s of consents; track s) {
              <label class="check"><input type="radio" formControlName="consent" [value]="s" [attr.data-test]="'consent-' + s" /> {{ 'psych.assessments.consent.' + s | transloco }}</label>
            }
          </fieldset>
        </form>
        <ng-container uiDialogActions>
          <button uiButton variant="ghost" type="button" (click)="creating.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="submit" form="create-form" [disabled]="busy()" data-test="create-submit">{{ 'psych.assessments.create.submit' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: PSYCH_STYLES + `
    .h1 { font-size: 18px; font-weight: 600; margin: 0 0 4px; }
    .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(300px, 1fr)); gap: 12px; margin: 12px 0 16px; }
    .scroll { overflow-x: auto; }
    .t { width: 100%; min-width: 640px; border-collapse: collapse; font-size: 13px; }
    .t th, .t td { text-align: left; padding: 6px 8px; border-bottom: 1px solid var(--ui-line); white-space: nowrap; }
    fieldset { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; display: flex; flex-direction: column; gap: 6px; }
    legend { font-size: 12px; font-weight: 600; padding: 0 4px; }
    .check { display: flex; gap: 8px; align-items: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssessmentQueue implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  /** Після повернення з картки оцінки фокус — на її посилання в черзі чи списку. */
  protected readonly ls = listState('psych-assessments');
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');

  protected readonly counts = signal<PsychAssessmentCountsDto | null>(null);
  protected readonly queue = signal<PsychAssessmentQueueItemDto[]>([]);
  protected readonly items = signal<PsychAssessmentListItemDto[]>([]);
  protected readonly off = signal(false);
  protected readonly creating = signal<PsychAssessmentQueueItemDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly consents = CONSENT_SOURCES;
  protected readonly today = kyivToday();
  protected readonly n = num;
  protected readonly code = assessmentCode;
  /** Види процедур, яких у картці заявки ще немає. */
  protected free(q: PsychAssessmentQueueItemDto): string[] {
    return ACTIVITY_TYPES.filter((t) => !q.assessments.some((a) => a.procedures.some((p) => p.activityType === t)));
  }
  protected tone(c: string) { return CONCLUSION_TONE[c] ?? 'neutral'; }

  protected readonly createForm = new FormGroup({
    activityType: new FormControl<string>('diagnostics', { nonNullable: true }),
    heldOn: new FormControl(kyivToday(), { nonNullable: true }),
    consent: new FormControl<string>('psychologist_written', { nonNullable: true }),
  });

  ngOnInit(): void { this.reload(); }

  /** Перечитує лічильники, чергу й картки — після дії стан «чекають»/«чернетки» актуальний. */
  reload(): void {
    this.pending = 2;
    this.api.getPsychDashboard().subscribe({ next: (d) => this.counts.set(d.assessments ?? null), error: () => undefined });
    this.api.listPsychAssessments({}, quiet()).subscribe({
      next: (p) => { this.items.set(p.items ?? []); this.loadedOne(); },
      error: (e: HttpErrorResponse) => { if (e.status === 404) this.off.set(true); },
    });
    this.api.listPsychAssessmentQueue().subscribe((q) => { this.queue.set(q); this.loadedOne(); });
  }

  protected readonly refreshing = signal(false);

  /** Кнопка «Оновити»: окремо підтверджує, що дані перечитано, бо в черзі могло нічого не змінитися. */
  protected refresh(): void {
    this.refreshing.set(true);
    this.api.listPsychAssessmentQueue().subscribe({
      next: (q) => { this.queue.set(q); this.refreshing.set(false); this.toast.success(this.i18n.translate('psych.assessments.queue.refreshed')); },
      error: () => this.refreshing.set(false),
    });
    this.api.getPsychDashboard().subscribe({ next: (d) => this.counts.set(d.assessments ?? null), error: () => undefined });
  }

  private pending = 0;
  /** Фокус на відкриту раніше оцінку — коли прочитано і чергу, і список. */
  private loadedOne(): void { if (--this.pending === 0) this.ls.restoreFocus(); }

  protected startCreate(item: PsychAssessmentQueueItemDto): void {
    this.createForm.reset({ activityType: this.free(item)[0], heldOn: kyivToday(), consent: 'psychologist_written' });
    this.creating.set(item);
  }

  protected create(applicationId: string): void {
    if (this.busy()) return;
    const v = this.createForm.getRawValue();
    this.busy.set(true);
    this.api.createPsychAssessment({ body: {
      applicationId, manualCandidate: null, activityType: v.activityType, heldOn: v.heldOn, consent: { source: v.consent },
    } }, quiet()).subscribe({
      next: (a) => { this.busy.set(false); this.creating.set(null); this.router.navigate(['/psych/assessments', a.id]); },
      error: (e: HttpErrorResponse) => {
        this.busy.set(false);
        if (problemCode(e) === 'assessment_exists') {
          this.creating.set(null);
          this.toast.error(this.i18n.translate('psych.assessments.create.exists'));
          this.reload();
          focusLater(() => this.heading()?.nativeElement);
        } else {
          this.toast.error((e.error as { title?: string } | null)?.title ?? e.message);
        }
      },
    });
  }
}
