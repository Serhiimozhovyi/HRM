import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, ElementRef, OnInit, computed, inject, input, signal, viewChild } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychAssessmentCommentDto, PsychAssessmentDto, PsychologyService } from 'api';
import { concatMap, of } from 'rxjs';
import { UiButton, UiDialog, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { CONCLUSIONS, CONCLUSION_TONE, REASON_MIN, assessmentCode, focusLater, needsComment } from './assessment-common';
import { PSYCH_STYLES, num, problemCode, quiet, trimOrNull } from './psych-common';
import { ListMemory } from '../../core/list-state';

type Panel = 'finalize' | 'reason' | 'amend' | null;

/**
 * Картка оцінки кандидата (F-607, F-609): чернетка → «Передати висновок?»; коментар колеги — лише з причиною й після аудиту;
 * нова редакція з причиною. Без ПІБ кандидата: заголовок — код `PD-0042`.
 */
@Component({
  selector: 'app-assessment-card',
  imports: [ReactiveFormsModule, RouterLink, TranslocoPipe, UiButton, UiDialog, UiFormField, UiStatusBadge, KyivDatePipe],
  template: `
    <a routerLink="/psych/assessments" [queryParams]="back.params('psych-assessments')" class="small">← {{ 'psych.assessments.card.back' | transloco }}</a>
    @if (a(); as a) {
      <h1 #heading tabindex="-1" class="h1" data-test="card-title">{{ 'psych.assessments.card.title' | transloco: { code: code(a.code) } }}</h1>
      <div class="row">
        <ui-status-badge [tone]="a.status === 'final' ? 'ok' : 'warn'" data-test="card-status">{{ 'psych.assessments.status.' + a.status | transloco }}</ui-status-badge>
        @if (a.status === 'final') { <span class="chip" data-test="card-revision">{{ 'psych.assessments.card.revision' | transloco: { n: n(a.revision) } }}</span> }
      </div>
      <section class="card">
        <dl>
          <dt>{{ 'psych.assessments.create.activity' | transloco }}</dt><dd>{{ 'psych.assessments.activity.' + a.activityType | transloco }}</dd>
          <dt>{{ 'psych.assessments.create.heldOn' | transloco }}</dt><dd>{{ a.heldOn | kyivDate }}</dd>
          <dt>{{ 'psych.assessments.consent.legend' | transloco }}</dt><dd>{{ 'psych.assessments.consent.' + a.consent.source | transloco }}</dd>
          @if (a.status === 'final') {
            <dt>{{ 'psych.assessments.card.conclusionLegend' | transloco }}</dt>
            <dd #result tabindex="-1" data-test="card-conclusion"><ui-status-badge [tone]="tone(a.conclusion)">{{ 'psych.assessments.conclusion.' + (a.conclusion ?? 'none') | transloco }}</ui-status-badge></dd>
            <dt>{{ 'psych.assessments.card.comment' | transloco }}</dt>
            <dd data-test="comment-flag">{{ (a.hasComment ? 'psych.assessments.card.commentPresent' : 'psych.assessments.card.commentAbsent') | transloco }}</dd>
          }
        </dl>
        @if (comment(); as c) {
          <div class="notice" data-test="comment-text"><div class="stack">
            @if (c.comment) { <p>{{ c.comment }}</p> }
            @if (c.adaptationNotes) { <p><strong>{{ 'psych.assessments.card.notes' | transloco }}:</strong> {{ c.adaptationNotes }}</p> }
          </div></div>
        }
        @if (auditError()) { <p class="notice warn" role="alert" data-test="audit-failed">{{ 'psych.assessments.card.auditFailed' | transloco }}</p> }
        <div class="row">
          @if (a.status === 'final' && a.hasComment && !comment() && (a.isMine || lead)) {
            <button uiButton size="sm" type="button" (click)="showComment(a)" data-test="show-comment">{{ 'psych.assessments.card.showComment' | transloco }}</button>
          }
          @if (a.status === 'final' && (a.isMine || lead)) {
            <button uiButton size="sm" type="button" (click)="openAmend(a)" data-test="amend">{{ 'psych.assessments.card.amend' | transloco }}</button>
          }
        </div>
      </section>

      @if (a.status === 'draft' && (a.isMine || lead)) {
        <form class="card form" [formGroup]="draft" (ngSubmit)="save(a)" novalidate data-test="draft-form">
          <fieldset [attr.aria-describedby]="conclusionError() ? 'conclusion-error' : null">
            <legend>{{ 'psych.assessments.card.conclusionLegend' | transloco }}</legend>
            @for (c of conclusions; track c) {
              <label class="check"><input type="radio" formControlName="conclusion" [value]="c" [attr.data-test]="'conclusion-' + c" /> {{ 'psych.assessments.conclusion.' + c | transloco }}</label>
            }
            @if (conclusionError()) { <span id="conclusion-error" class="err" role="alert">{{ 'psych.assessments.card.conclusionRequired' | transloco }}</span> }
          </fieldset>
          @if (a.isMine) {
            <label for="draft-comment" class="lbl">{{ 'psych.assessments.card.comment' | transloco }}</label>
            <textarea id="draft-comment" formControlName="comment" data-test="draft-comment"
                      [attr.aria-invalid]="commentError()" [attr.aria-describedby]="commentError() ? 'comment-error' : null"></textarea>
            @if (commentError()) { <span id="comment-error" class="err" role="alert" data-test="comment-error">{{ 'psych.assessments.card.commentRequired' | transloco }}</span> }
            <label for="draft-notes" class="lbl">{{ 'psych.assessments.card.notes' | transloco }}</label>
            <textarea id="draft-notes" formControlName="notes" data-test="draft-notes"></textarea>
          }
          <p class="ui-mute small">{{ 'psych.assessments.card.draftsTtl' | transloco }}</p>
          <div class="row">
            <button uiButton type="submit" [disabled]="busy() || auditError()" data-test="save-draft">{{ 'psych.assessments.card.save' | transloco }}</button>
            <button uiButton variant="primary" type="button" [disabled]="busy() || auditError()" (click)="askFinalize()" data-test="finalize">{{ 'psych.assessments.card.finalize' | transloco }}</button>
          </div>
        </form>
      }

      @switch (panel()) {
        @case ('finalize') {
          <ui-dialog [title]="'psych.assessments.card.finalizeTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="panel.set(null)">
            <p id="finalize-text">{{ 'psych.assessments.card.finalizeText' | transloco }}</p>
            <ng-container uiDialogActions>
              <button uiButton variant="ghost" type="button" (click)="panel.set(null)">{{ 'app.cancel' | transloco }}</button>
              <button uiButton variant="primary" type="button" aria-describedby="finalize-text" [disabled]="busy()" (click)="finalize(a)" data-test="finalize-confirm">{{ 'psych.assessments.card.finalize' | transloco }}</button>
            </ng-container>
          </ui-dialog>
        }
        @case ('reason') {
          <ui-dialog [title]="'psych.assessments.card.commentReasonTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="panel.set(null)">
            <p class="ui-mute small">{{ 'psych.assessments.card.commentReasonText' | transloco }}</p>
            <ui-form-field #rf [label]="'psych.assessments.card.reason' | transloco" [required]="true" [error]="reasonError() ? ('psych.assessments.card.reasonShort' | transloco) : ''">
              <textarea [id]="rf.controlId" [formControl]="reason" [attr.aria-describedby]="reasonError() ? rf.controlId + '-error' : null" data-test="reason"></textarea>
            </ui-form-field>
            <ng-container uiDialogActions>
              <button uiButton variant="ghost" type="button" (click)="panel.set(null)">{{ 'app.cancel' | transloco }}</button>
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="readWithReason(a)" data-test="reason-confirm">{{ 'psych.assessments.card.show' | transloco }}</button>
            </ng-container>
          </ui-dialog>
        }
        @case ('amend') {
          <ui-dialog [title]="'psych.assessments.card.amendTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="panel.set(null)">
            <form id="amend-form" class="stack" [formGroup]="amendForm" (ngSubmit)="amend(a)" novalidate>
              <fieldset><legend>{{ 'psych.assessments.card.conclusionLegend' | transloco }}</legend>
                @for (c of conclusions; track c) {
                  <label class="check"><input type="radio" formControlName="conclusion" [value]="c" [attr.data-test]="'amend-' + c" /> {{ 'psych.assessments.conclusion.' + c | transloco }}</label>
                }
              </fieldset>
              <ui-form-field #an [label]="'psych.assessments.card.notes' | transloco">
                <textarea [id]="an.controlId" formControlName="notes"></textarea>
              </ui-form-field>
              <ui-form-field #ar [label]="'psych.assessments.card.reason' | transloco" [required]="true" [error]="amendError()">
                <textarea [id]="ar.controlId" formControlName="reason" [attr.aria-describedby]="amendError() ? ar.controlId + '-error' : 'amend-text'" data-test="amend-reason"></textarea>
              </ui-form-field>
              <p id="amend-text" class="notice warn">{{ 'psych.assessments.card.amendText' | transloco }}</p>
            </form>
            <ng-container uiDialogActions>
              <button uiButton variant="ghost" type="button" (click)="panel.set(null)">{{ 'app.cancel' | transloco }}</button>
              <button uiButton variant="primary" type="submit" form="amend-form" [disabled]="busy()" data-test="amend-confirm">{{ 'psych.assessments.card.amendSubmit' | transloco }}</button>
            </ng-container>
          </ui-dialog>
        }
      }
    }
  `,
  styles: PSYCH_STYLES + `
    :host { display: flex; flex-direction: column; gap: 12px; }
    .h1 { font-size: 18px; font-weight: 600; margin: 0; }
    fieldset { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; display: flex; flex-direction: column; gap: 6px; }
    legend { font-size: 12px; font-weight: 600; padding: 0 4px; }
    .check { display: flex; gap: 8px; align-items: center; }
    .lbl { font-size: 12px; font-weight: 600; }
    .err { color: var(--ui-bad); font-size: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssessmentCard implements OnInit {
  /** Хлібні крихти повертають у список із тим самим станом (фільтри, довжина) і фокусом на рядку. */
  protected readonly back = inject(ListMemory);
  readonly id = input.required<string>();
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly lead = inject(AuthService).hasPermission(PERMISSIONS.psychStaffManage);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  private readonly result = viewChild<ElementRef<HTMLElement>>('result');

  protected readonly a = signal<PsychAssessmentDto | null>(null);
  protected readonly comment = signal<PsychAssessmentCommentDto | null>(null);
  protected readonly panel = signal<Panel>(null);
  protected readonly busy = signal(false);
  protected readonly auditError = signal(false);
  protected readonly conclusionError = signal(false);
  protected readonly commentError = signal(false);
  protected readonly reasonError = signal(false);
  protected readonly amendError = signal('');
  protected readonly conclusions = CONCLUSIONS;
  protected readonly n = num;
  protected readonly code = assessmentCode;
  protected readonly isDraft = computed(() => this.a()?.status === 'draft');
  protected tone(c: string | null | undefined) { return CONCLUSION_TONE[c ?? ''] ?? 'neutral'; }

  protected readonly draft = new FormGroup({
    conclusion: new FormControl<string | null>(null),
    comment: new FormControl('', { nonNullable: true }),
    notes: new FormControl('', { nonNullable: true }),
  });
  protected readonly reason = new FormControl('', { nonNullable: true });
  protected readonly amendForm = new FormGroup({
    conclusion: new FormControl<string | null>(null),
    notes: new FormControl('', { nonNullable: true }),
    reason: new FormControl('', { nonNullable: true }),
  });

  ngOnInit(): void { this.load(); }

  private load(after?: () => void): void {
    this.api.getPsychAssessment({ id: this.id() }).subscribe((a) => {
      this.a.set(a);
      if (a.status === 'draft') {
        this.draft.patchValue({ conclusion: a.conclusion ?? null });
        // Автор бачить власний коментар у чернетці; колегам — лише через причину (F-609).
        if (a.isMine && a.hasComment) {
          this.api.readPsychAssessmentComment({ id: a.id, body: null }, quiet()).subscribe({
            next: (c) => this.draft.patchValue({ comment: c.comment ?? '', notes: c.adaptationNotes ?? '' }),
            // Збій читання: форму блокуємо, щоб «Зберегти» не затерло коментар порожнім.
            error: () => { this.auditError.set(true); this.draft.disable(); },
          });
        }
      }
      after?.();
    });
  }

  private validDraft(): boolean {
    const v = this.draft.getRawValue();
    this.conclusionError.set(!v.conclusion);
    this.commentError.set(!!this.a()?.isMine && needsComment(v.conclusion) && !v.comment.trim());
    return !this.conclusionError() && !this.commentError();
  }

  /** Зберігає висновок і (для автора) коментар; повертає свіжу картку. */
  private persist(a: PsychAssessmentDto) {
    const v = this.draft.getRawValue();
    const base = this.api.updatePsychAssessment({ id: a.id, body: {
      activityType: null, heldOn: null, conclusion: v.conclusion, version: a.version, clearConclusion: !v.conclusion,
    } });
    return base.pipe(concatMap((u) => a.isMine
      ? this.api.updatePsychAssessmentComment({ id: a.id, body: { comment: trimOrNull(v.comment), adaptationNotes: trimOrNull(v.notes), version: u.version } })
      : of(u)));
  }

  protected save(a: PsychAssessmentDto): void {
    if (this.busy() || this.auditError()) return;
    this.busy.set(true);
    this.persist(a).subscribe({
      next: (u) => { this.busy.set(false); this.a.set(u); this.toast.success(this.i18n.translate('psych.assessments.card.saved')); },
      error: () => this.busy.set(false),
    });
  }

  protected askFinalize(): void {
    if (this.validDraft()) this.panel.set('finalize');
  }

  protected finalize(a: PsychAssessmentDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.persist(a).pipe(concatMap((u) => this.api.finalizePsychAssessment({ id: a.id, body: { version: u.version } }))).subscribe({
      next: (f) => {
        this.busy.set(false);
        this.panel.set(null);
        this.a.set(f);
        this.toast.success(this.i18n.translate('psych.assessments.card.finalized'));
        focusLater(() => this.result()?.nativeElement, () => this.heading()?.nativeElement);
      },
      error: () => { this.busy.set(false); this.panel.set(null); this.load(); },
    });
  }

  protected showComment(a: PsychAssessmentDto): void {
    if (a.isMine) { this.read(a, null); return; }
    this.reason.reset('');
    this.reasonError.set(false);
    this.panel.set('reason');
  }

  protected readWithReason(a: PsychAssessmentDto): void {
    const r = this.reason.value.trim();
    this.reasonError.set(r.length < REASON_MIN);
    if (this.reasonError()) return;
    this.read(a, r);
  }

  /** Текст показуємо лише після успішного запису в журнал; 503 — без тексту. */
  private read(a: PsychAssessmentDto, reason: string | null): void {
    this.busy.set(true);
    this.auditError.set(false);
    this.api.readPsychAssessmentComment({ id: a.id, body: { reason } }, quiet()).subscribe({
      next: (c) => { this.busy.set(false); this.panel.set(null); this.comment.set(c); },
      error: (e: HttpErrorResponse) => {
        this.busy.set(false);
        this.panel.set(null);
        if (e.status === 503) this.auditError.set(true);
        else this.toast.error((e.error as { title?: string } | null)?.title ?? e.message);
        focusLater(() => this.heading()?.nativeElement);
      },
    });
  }

  protected openAmend(a: PsychAssessmentDto): void {
    this.amendForm.reset({ conclusion: a.conclusion ?? null, notes: '', reason: '' });
    this.amendError.set('');
    this.panel.set('amend');
  }

  protected amend(a: PsychAssessmentDto): void {
    if (this.busy()) return;
    const v = this.amendForm.getRawValue();
    if (v.reason.trim().length < REASON_MIN) { this.amendError.set(this.i18n.translate('psych.assessments.card.reasonShort')); return; }
    this.busy.set(true);
    this.api.amendPsychAssessment({ id: a.id, body: {
      conclusion: v.conclusion, adaptationNotes: trimOrNull(v.notes), reason: v.reason.trim(), version: a.version,
    } }, quiet()).subscribe({
      next: (u) => {
        this.busy.set(false);
        this.panel.set(null);
        this.a.set(u);
        this.comment.set(null);
        this.toast.success(this.i18n.translate('psych.assessments.card.amended'));
        focusLater(() => this.result()?.nativeElement, () => this.heading()?.nativeElement);
      },
      error: (e: HttpErrorResponse) => {
        this.busy.set(false);
        const code = problemCode(e);
        this.amendError.set(code === 'nothing_changed' ? this.i18n.translate('psych.assessments.card.nothingChanged')
          : code === 'reason_required' ? this.i18n.translate('psych.assessments.card.reasonShort')
          : (e.error as { title?: string } | null)?.title ?? e.message);
      },
    });
  }
}
