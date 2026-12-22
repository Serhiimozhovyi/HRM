import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { PsychAssessmentCandidateDto, PsychAssessmentDto, PsychologyService } from 'api';
import { UiButton, UiDateInput, UiDialog, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { ListMemory } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { ACTIVITY_TYPES, CONCLUSION_TONE, CONSENT_SOURCES, assessmentCode } from './assessment-common';
import { AssessmentProcedure } from './assessment-procedure';
import { PSYCH_STYLES, kyivToday, num, quiet } from './psych-common';

/**
 * Картка оцінки кандидата (F-607, F-609, БВ-18): одна на кандидата, процедури (діагностика, співбесіда) — окремими блоками, висновок картки —
 * найсуворіший із переданих. Без ПІБ кандидата: заголовок — код `PD-0042`.
 */
@Component({
  selector: 'app-assessment-card',
  imports: [ReactiveFormsModule, RouterLink, TranslocoPipe, UiButton, UiDateInput, UiDialog, UiFormField, UiStatusBadge, AssessmentProcedure],
  template: `
    <a routerLink="/psych/assessments" [queryParams]="back.params('psych-assessments')" class="small">← {{ 'psych.assessments.card.back' | transloco }}</a>
    @if (a(); as a) {
      <h1 tabindex="-1" class="h1" data-test="card-title">{{ 'psych.assessments.card.title' | transloco: { code: code(a.code) } }}</h1>
      <div class="row">
        <ui-status-badge [tone]="a.status === 'final' ? 'ok' : 'warn'" data-test="card-status">{{ 'psych.assessments.status.' + a.status | transloco }}</ui-status-badge>
        @if (a.status === 'final') {
          <span class="chip" data-test="card-revision">{{ 'psych.assessments.card.revision' | transloco: { n: n(a.revision) } }}</span>
          <span>{{ 'psych.assessments.card.overall' | transloco }}:</span>
          <ui-status-badge [tone]="tone(a.conclusion)" data-test="card-conclusion">{{ 'psych.assessments.conclusion.' + (a.conclusion ?? 'none') | transloco }}</ui-status-badge>
        }
      </div>
      @if (a.isMine || lead) {
        <p class="row cand" data-test="candidate">
          @if (candidate(); as p) {
            <strong data-test="candidate-name">{{ p.fullName }}</strong>
            <span class="ui-mute">{{ about(p) }}</span>
          } @else {
            <button uiButton size="sm" type="button" [disabled]="revealing()" (click)="reveal(a)" data-test="candidate-reveal">{{ 'psych.assessments.card.showCandidate' | transloco }}</button>
            <span class="ui-mute small">{{ (revealFailed() ? 'psych.schedule.nameUnavailable' : 'psych.assessments.card.showCandidateNote') | transloco }}</span>
          }
        </p>
      }
      @if (a.procedures.length > 1) { <p class="ui-mute small" data-test="strictest-note">{{ 'psych.assessments.card.strictest' | transloco }}</p> }
      @for (p of a.procedures; track p.activityType) {
        <app-assessment-procedure [card]="a" [activityType]="p.activityType" (updated)="update($event)" (stale)="reload()" />
      }
      @if (missing(); as m) {
        <div class="row">
          <button uiButton size="sm" type="button" (click)="startAdd()" data-test="add-procedure">{{ 'psych.assessments.card.add.' + m | transloco }}</button>
        </div>
        @if (adding()) {
          <ui-dialog [title]="'psych.assessments.card.add.' + m | transloco" [closeLabel]="'app.close' | transloco" (closed)="adding.set(false)">
            <form id="add-form" class="stack" [formGroup]="addForm" (ngSubmit)="add(a, m)" novalidate>
              <ui-form-field #ho [label]="'psych.assessments.create.heldOn' | transloco" [required]="true">
                <ui-date-input [inputId]="ho.controlId" formControlName="heldOn" [max]="today" data-test="add-held-on" />
              </ui-form-field>
              <fieldset><legend>{{ 'psych.assessments.consent.legend' | transloco }}</legend>
                @for (s of consents; track s) {
                  <label class="check"><input type="radio" formControlName="consent" [value]="s" /> {{ 'psych.assessments.consent.' + s | transloco }}</label>
                }
              </fieldset>
            </form>
            <ng-container uiDialogActions>
              <button uiButton variant="ghost" type="button" (click)="adding.set(false)">{{ 'app.cancel' | transloco }}</button>
              <button uiButton variant="primary" type="submit" form="add-form" [disabled]="busy()" data-test="add-submit">{{ 'psych.assessments.create.submit' | transloco }}</button>
            </ng-container>
          </ui-dialog>
        }
      }
    }
  `,
  styles: PSYCH_STYLES + `
    :host { display: flex; flex-direction: column; gap: 12px; }
    .cand { margin: 0; }
    .h1 { font-size: 18px; font-weight: 600; margin: 0; }
    fieldset { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; display: flex; flex-direction: column; gap: 6px; }
    legend { font-size: 12px; font-weight: 600; padding: 0 4px; }
    .check { display: flex; gap: 8px; align-items: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssessmentCard implements OnInit {
  /** Хлібні крихти повертають у список із тим самим станом (фільтри, довжина) і фокусом на рядку. */
  protected readonly back = inject(ListMemory);
  readonly id = input.required<string>();
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  protected readonly lead = inject(AuthService).hasPermission(PERMISSIONS.psychStaffManage);

  protected readonly a = signal<PsychAssessmentDto | null>(null);
  /** ПІБ кандидата — лише за кліком: читання фіксується в журналі доступу. Ніде не зберігається, з виходом із картки зникає. */
  protected readonly candidate = signal<PsychAssessmentCandidateDto | null>(null);
  protected readonly revealing = signal(false);
  protected readonly revealFailed = signal(false);
  protected readonly adding = signal(false);
  protected readonly busy = signal(false);
  /** Вид процедури, якої в картці немає й яку може додати автор чи головний. */
  protected readonly missing = computed(() => {
    const a = this.a();
    return a && (a.isMine || this.lead) ? ACTIVITY_TYPES.find((t) => !a.procedures.some((p) => p.activityType === t)) ?? null : null;
  });
  protected readonly consents = CONSENT_SOURCES;
  protected readonly today = kyivToday();
  protected readonly n = num;
  protected readonly code = assessmentCode;
  protected tone(c: string | null | undefined) { return CONCLUSION_TONE[c ?? ''] ?? 'neutral'; }

  protected readonly addForm = new FormGroup({
    heldOn: new FormControl(kyivToday(), { nonNullable: true }),
    consent: new FormControl<string>('psychologist_written', { nonNullable: true }),
  });

  ngOnInit(): void { this.reload(); }

  protected reveal(a: PsychAssessmentDto): void {
    if (this.revealing()) return;
    this.revealing.set(true);
    this.revealFailed.set(false);
    this.api.readPsychAssessmentCandidate({ id: a.id }, quiet()).subscribe({
      next: (p) => { this.revealing.set(false); this.candidate.set(p); },
      error: () => { this.revealing.set(false); this.revealFailed.set(true); },
    });
  }

  protected about(p: PsychAssessmentCandidateDto): string { return [p.vacancy, p.department, p.enterprise].filter(Boolean).join(' · '); }

  /** Після конфлікту версій: свіжа картка й версія; блоки процедур живуть далі, тож введений, але не збережений текст лишається. */
  protected reload(): void {
    this.api.getPsychAssessment({ id: this.id() }).subscribe((a) => this.a.set(a));
  }

  protected update(a: PsychAssessmentDto): void { this.a.set(a); }

  protected startAdd(): void {
    this.addForm.reset({ heldOn: kyivToday(), consent: 'psychologist_written' });
    this.adding.set(true);
  }

  protected add(a: PsychAssessmentDto, activityType: string): void {
    if (this.busy()) return;
    const v = this.addForm.getRawValue();
    this.busy.set(true);
    this.api.addPsychAssessmentProcedure({ id: a.id, body: { activityType, heldOn: v.heldOn, consent: { source: v.consent }, version: a.version } }, quiet()).subscribe({
      next: (u) => { this.busy.set(false); this.adding.set(false); this.a.set(u); },
      error: (e: HttpErrorResponse) => {
        this.busy.set(false);
        this.toast.error((e.error as { title?: string } | null)?.title ?? e.message);
        // 409: процедуру додав колега або картку змінено — показуємо свіжий стан.
        if (e.status === 409) { this.adding.set(false); this.reload(); }
      },
    });
  }
}
