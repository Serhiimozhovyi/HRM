import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, ElementRef, OnInit, computed, effect, inject, input, output, signal, untracked, viewChild } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychAssessmentCommentDto, PsychAssessmentDto, PsychAssessmentProcedureDto, PsychologyService } from 'api';
import { concatMap, of, tap } from 'rxjs';
import { UiButton, UiDialog, UiFormField, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { CONCLUSIONS, CONCLUSION_TONE, REASON_MIN, focusLater, needsComment } from './assessment-common';
import { PSYCH_STYLES, num, problemCode, quiet, trimOrNull } from './psych-common';

type Panel = 'finalize' | 'reason' | 'amend' | null;

/**
 * Процедура картки кандидата (діагностика чи співбесіда, БВ-18): чернетка → «Передати висновок?»; коментар колеги — лише з причиною й
 * після аудиту; нова редакція з причиною. Дії має лише автор процедури й головний. Чернетка тримає введене, коли картку оновлює сусідня.
 */
@Component({
  selector: 'app-assessment-procedure',
  imports: [ReactiveFormsModule, TranslocoPipe, UiButton, UiDialog, UiFormField, UiStatusBadge, KyivDatePipe],
  template: `
    @if (p(); as p) {
      @let a = card();
      <section class="card" [attr.aria-labelledby]="uid('h')" [attr.data-test]="'procedure-' + p.activityType">
        <div class="row">
          <h2 #heading tabindex="-1" class="h2 grow" [id]="uid('h')">{{ 'psych.assessments.activity.' + p.activityType | transloco }}</h2>
          <ui-status-badge [tone]="p.status === 'final' ? 'ok' : 'warn'" data-test="procedure-status">{{ 'psych.assessments.status.' + p.status | transloco }}</ui-status-badge>
          @if (p.status === 'final') { <span class="chip">{{ 'psych.assessments.card.revision' | transloco: { n: n(p.revision) } }}</span> }
        </div>
        <dl>
          <dt>{{ 'psych.assessments.create.heldOn' | transloco }}</dt><dd>{{ p.heldOn | kyivDate }}</dd>
          <dt>{{ 'psych.assessments.consent.legend' | transloco }}</dt><dd>{{ 'psych.assessments.consent.' + p.consent.source | transloco }}</dd>
          @if (p.status === 'final') {
            <dt>{{ 'psych.assessments.card.conclusionLegend' | transloco }}</dt>
            <dd #result tabindex="-1" data-test="procedure-conclusion"><ui-status-badge [tone]="tone(p.conclusion)">{{ 'psych.assessments.conclusion.' + (p.conclusion ?? 'none') | transloco }}</ui-status-badge></dd>
            <dt>{{ 'psych.assessments.card.comment' | transloco }}</dt>
            <dd data-test="comment-flag">{{ (p.hasComment ? 'psych.assessments.card.commentPresent' : 'psych.assessments.card.commentAbsent') | transloco }}</dd>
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
          @if (p.status === 'final' && p.hasComment && !comment() && (p.isMine || lead)) {
            <button uiButton size="sm" type="button" (click)="showComment(a)" data-test="show-comment">{{ 'psych.assessments.card.showComment' | transloco }}</button>
          }
          @if (p.status === 'final' && (p.isMine || lead)) {
            <button uiButton size="sm" type="button" (click)="openAmend()" data-test="amend">{{ 'psych.assessments.card.amend' | transloco }}</button>
          }
        </div>
      </section>

      @if (p.status === 'draft' && (p.isMine || lead)) {
        <form class="card form" [formGroup]="draft" (ngSubmit)="save(a)" novalidate data-test="draft-form">
          <fieldset [attr.aria-describedby]="conclusionError() ? uid('conclusion-error') : null">
            <legend>{{ 'psych.assessments.card.conclusionLegend' | transloco }}</legend>
            @for (c of conclusions; track c) {
              <label class="check"><input type="radio" formControlName="conclusion" [value]="c" [attr.data-test]="'conclusion-' + c" /> {{ 'psych.assessments.conclusion.' + c | transloco }}</label>
            }
            @if (conclusionError()) { <span [id]="uid('conclusion-error')" class="err" role="alert">{{ 'psych.assessments.card.conclusionRequired' | transloco }}</span> }
          </fieldset>
          @if (p.isMine) {
            <label [attr.for]="uid('draft-comment')" class="lbl">{{ 'psych.assessments.card.comment' | transloco }}</label>
            <textarea [id]="uid('draft-comment')" formControlName="comment" data-test="draft-comment"
                      [attr.aria-invalid]="commentError()" [attr.aria-describedby]="commentError() ? uid('comment-error') : null"></textarea>
            @if (commentError()) { <span [id]="uid('comment-error')" class="err" role="alert" data-test="comment-error">{{ 'psych.assessments.card.commentRequired' | transloco }}</span> }
            <label [attr.for]="uid('draft-notes')" class="lbl">{{ 'psych.assessments.card.notes' | transloco }}</label>
            <textarea [id]="uid('draft-notes')" formControlName="notes" data-test="draft-notes"></textarea>
          }
          @if (conflict()) {
            <div class="notice warn" role="alert" data-test="conflict"><div class="stack">
              <p>{{ 'psych.assessments.card.conflict' | transloco }}</p>
              <p><strong>{{ 'psych.assessments.card.conflictSaved' | transloco }}:</strong> {{ 'psych.assessments.conclusion.' + (p.conclusion ?? 'none') | transloco }}</p>
              @if (saved(); as s) {
                @if (s.comment) { <p data-test="conflict-comment">{{ s.comment }}</p> }
                @if (s.adaptationNotes) { <p>{{ 'psych.assessments.card.notes' | transloco }}: {{ s.adaptationNotes }}</p> }
              }
              @if (savedError()) {
                <p data-test="conflict-failed">{{ 'psych.assessments.card.auditFailed' | transloco }}</p>
                <div class="row"><button uiButton size="sm" type="button" (click)="loadSaved()" data-test="conflict-reload">{{ 'psych.assessments.card.show' | transloco }}</button></div>
              }
              <div class="row">
                <button uiButton size="sm" type="button" [disabled]="p.isMine && !saved()" (click)="takeSaved()" data-test="conflict-take">{{ 'psych.assessments.card.conflictTake' | transloco }}</button>
                <button uiButton size="sm" type="button" [disabled]="p.isMine && !saved()" (click)="keepMine()" data-test="conflict-keep">{{ 'psych.assessments.card.conflictKeep' | transloco }}</button>
              </div>
            </div></div>
          }
          <p class="ui-mute small">{{ 'psych.assessments.card.draftsTtl' | transloco }}</p>
          <div class="row">
            <button uiButton type="submit" [disabled]="busy() || auditError() || conflict()" data-test="save-draft">{{ 'psych.assessments.card.save' | transloco }}</button>
            <button uiButton variant="primary" type="button" [disabled]="busy() || auditError() || conflict()" (click)="askFinalize()" data-test="finalize">{{ 'psych.assessments.card.finalize' | transloco }}</button>
          </div>
        </form>
      }

      @if (unsent(); as u) {
        <div class="notice warn" role="alert" data-test="unsent"><div class="stack">
          <p>{{ 'psych.assessments.card.unsent' | transloco }}</p>
          @if (u.comment) { <p data-test="unsent-comment">{{ u.comment }}</p> }
          @if (u.notes) { <p>{{ 'psych.assessments.card.notes' | transloco }}: {{ u.notes }}</p> }
          <div class="row"><button uiButton size="sm" type="button" (click)="dropUnsent()" data-test="unsent-drop">{{ 'psych.assessments.card.unsentDrop' | transloco }}</button></div>
        </div></div>
      }

      @switch (panel()) {
        @case ('finalize') {
          <ui-dialog [title]="'psych.assessments.card.finalizeTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="panel.set(null)">
            <p [id]="uid('finalize-text')">{{ 'psych.assessments.card.finalizeText' | transloco }}</p>
            <ng-container uiDialogActions>
              <button uiButton variant="ghost" type="button" (click)="panel.set(null)">{{ 'app.cancel' | transloco }}</button>
              <button uiButton variant="primary" type="button" [attr.aria-describedby]="uid('finalize-text')" [disabled]="busy() || conflict()" (click)="finalize(a)" data-test="finalize-confirm">{{ 'psych.assessments.card.finalize' | transloco }}</button>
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
            <form [id]="uid('amend-form')" class="stack" [formGroup]="amendForm" (ngSubmit)="amend(a)" novalidate>
              <fieldset><legend>{{ 'psych.assessments.card.conclusionLegend' | transloco }}</legend>
                @for (c of conclusions; track c) {
                  <label class="check"><input type="radio" formControlName="conclusion" [value]="c" [attr.data-test]="'amend-' + c" /> {{ 'psych.assessments.conclusion.' + c | transloco }}</label>
                }
              </fieldset>
              <ui-form-field #an [label]="'psych.assessments.card.notes' | transloco">
                <textarea [id]="an.controlId" formControlName="notes"></textarea>
              </ui-form-field>
              <ui-form-field #ar [label]="'psych.assessments.card.reason' | transloco" [required]="true" [error]="amendError()">
                <textarea [id]="ar.controlId" formControlName="reason" [attr.aria-describedby]="amendError() ? ar.controlId + '-error' : uid('amend-text')" data-test="amend-reason"></textarea>
              </ui-form-field>
              @if (amendConflict()) {
                <div class="notice warn" role="alert" data-test="amend-conflict"><div class="stack">
                  <p>{{ 'psych.assessments.card.amendConflict' | transloco: { conclusion: ('psych.assessments.conclusion.' + (p.conclusion ?? 'none') | transloco) } }}</p>
                  <div class="row">
                    <button uiButton size="sm" type="button" (click)="takeAmend()" data-test="amend-take">{{ 'psych.assessments.card.conflictTake' | transloco }}</button>
                    <button uiButton size="sm" type="button" (click)="keepAmend()" data-test="amend-keep">{{ 'psych.assessments.card.conflictKeep' | transloco }}</button>
                  </div>
                </div></div>
              }
              <p [id]="uid('amend-text')" class="notice warn">{{ 'psych.assessments.card.amendText' | transloco }}</p>
            </form>
            <ng-container uiDialogActions>
              <button uiButton variant="ghost" type="button" (click)="panel.set(null)">{{ 'app.cancel' | transloco }}</button>
              <button uiButton variant="primary" type="submit" [attr.form]="uid('amend-form')" [disabled]="busy() || amendConflict()" data-test="amend-confirm">{{ 'psych.assessments.card.amendSubmit' | transloco }}</button>
            </ng-container>
          </ui-dialog>
        }
      }
    }
  `,
  styles: PSYCH_STYLES + `
    :host { display: flex; flex-direction: column; gap: 12px; }
    .h2 { font-size: 14px; font-weight: 600; margin: 0; }
    fieldset { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; display: flex; flex-direction: column; gap: 6px; }
    legend { font-size: 12px; font-weight: 600; padding: 0 4px; }
    .check { display: flex; gap: 8px; align-items: center; }
    .lbl { font-size: 12px; font-weight: 600; }
    .err { color: var(--ui-bad); font-size: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssessmentProcedure implements OnInit {
  readonly card = input.required<PsychAssessmentDto>();
  readonly activityType = input.required<string>();
  /** Свіжа картка після дії. */
  readonly updated = output<PsychAssessmentDto>();
  /** Дія не вдалася (напр. картку змінив колега) — батько перечитує картку. */
  readonly stale = output<void>();
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly lead = inject(AuthService).hasPermission(PERMISSIONS.psychStaffManage);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  private readonly result = viewChild<ElementRef<HTMLElement>>('result');

  protected readonly p = computed<PsychAssessmentProcedureDto | null>(() => this.card().procedures.find((x) => x.activityType === this.activityType()) ?? null);
  /** Унікальні id полів: на сторінці можуть стояти дві процедури. */
  protected uid(name: string): string { return `${this.activityType()}-${name}`; }
  /**
   * Версії процедури, відомі цьому блоку: з якої побудовано форму і власні записи. Невідома версія у свіжій картці — процедуру змінили в іншому
   * вікні чи головний психолог. Набір, а не остання версія: поки триває ланцюжок власних запитів, картка ще показує попередню.
   */
  private readonly known = signal<ReadonlySet<number>>(new Set());
  private readonly foreign = computed(() => { const p = this.p(); return !!p && this.known().size > 0 && !this.known().has(+p.version); });
  protected readonly conflict = computed(() => this.foreign() && this.p()?.status === 'draft');
  protected readonly savedError = signal(false);
  /** Набране, коли чернетку тим часом передали в іншому вікні: форми вже немає, але текст можна скопіювати. */
  protected readonly unsent = computed(() => {
    if (!this.foreign() || this.p()?.status !== 'final' || !this.draft.dirty) return null;
    const { comment, notes } = this.draft.getRawValue();
    return comment.trim() || notes.trim() ? { comment, notes } : null;
  });
  /** Версія процедури, яку автор бачив, коли відкрив «Нову редакцію». */
  private readonly amendBase = signal<number | null>(null);
  protected readonly amendConflict = computed(() => this.panel() === 'amend' && !this.busy() && +(this.p()?.version ?? 0) !== this.amendBase());
  /** Збережені тексти для порівняння під час конфлікту. */
  protected readonly saved = signal<PsychAssessmentCommentDto | null>(null);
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

  constructor() {
    // Конфлікт саме цієї процедури: показуємо збережене поруч із введеним, щоб повтор не затер його мовчки.
    effect(() => {
      if (this.conflict() && this.p()) untracked(() => this.loadSaved());
    });
  }

  /** Збережені тексти автора для порівняння; збій читання не блокує форму назавжди — його можна повторити. */
  protected loadSaved(): void {
    const p = this.p();
    this.saved.set(null);
    this.savedError.set(false);
    if (!p?.isMine) return;
    if (!p.hasComment && !p.hasAdaptationNotes) { this.saved.set({ comment: null, adaptationNotes: null }); return; }
    this.api.readPsychAssessmentComment({ id: this.card().id, body: { reason: null, procedure: p.activityType } }, quiet())
      .subscribe({ next: (c) => this.saved.set(c), error: () => this.savedError.set(true) });
  }

  ngOnInit(): void { this.fill(); }

  /** Форма зі збереженого стану процедури. */
  private fill(): void {
    const p = this.p();
    this.know(p);
    if (p?.status !== 'draft') return;
    this.draft.reset({ conclusion: p.conclusion ?? null, comment: '', notes: '' });
    // Автор бачить власний коментар у чернетці; колегам — лише через причину (F-609).
    if (p.isMine && (p.hasComment || p.hasAdaptationNotes)) {
      this.api.readPsychAssessmentComment({ id: this.card().id, body: { reason: null, procedure: p.activityType } }, quiet()).subscribe({
        next: (c) => this.draft.patchValue({ comment: c.comment ?? '', notes: c.adaptationNotes ?? '' }),
        // Збій читання: форму блокуємо, щоб «Зберегти» не затерло коментар порожнім.
        error: () => { this.auditError.set(true); this.draft.disable(); },
      });
    }
  }

  /** Форма з уже прочитаного збереженого: без повторного читання (і зайвого рядка журналу) й без миті з порожніми полями. */
  protected takeSaved(): void {
    const p = this.p();
    const s = this.saved();
    if (!p || (p.isMine && !s)) return;
    this.draft.reset({ conclusion: p.conclusion ?? null, comment: s?.comment ?? '', notes: s?.adaptationNotes ?? '' });
    this.know(p);
  }
  protected keepMine(): void { this.know(this.p()); }
  protected dropUnsent(): void { this.draft.reset(); this.know(this.p()); }

  protected takeAmend(): void { this.amendForm.patchValue({ conclusion: this.p()?.conclusion ?? null }); this.keepAmend(); }
  protected keepAmend(): void { this.amendBase.set(+(this.p()?.version ?? 0)); this.amendError.set(''); }

  private know(p: PsychAssessmentProcedureDto | null | undefined): void {
    if (p) this.known.update((k) => new Set(k).add(+p.version));
  }

  /** Власний запис: нова версія процедури — наша, а не чужа зміна. */
  private own(card: PsychAssessmentDto): void {
    this.know(card.procedures.find((x) => x.activityType === this.activityType()));
  }

  /** 409: батько перечитує картку, блок показує конфлікт; інші помилки показуємо як є. */
  private failed(e: HttpErrorResponse): void {
    if (e.status !== 409) this.toast.error((e.error as { title?: string } | null)?.title ?? e.message);
    else this.toast.error(this.i18n.translate('psych.assessments.card.retry'));
    this.stale.emit();
  }

  private validDraft(): boolean {
    const v = this.draft.getRawValue();
    this.conclusionError.set(!v.conclusion);
    this.commentError.set(!!this.p()?.isMine && needsComment(v.conclusion) && !v.comment.trim());
    return !this.conclusionError() && !this.commentError();
  }

  /** Зберігає висновок і (для автора) коментар; повертає свіжу картку. */
  private persist(a: PsychAssessmentDto) {
    const v = this.draft.getRawValue();
    const base = this.api.updatePsychAssessment({ id: a.id, body: {
      activityType: null, heldOn: null, conclusion: v.conclusion, version: a.version, clearConclusion: !v.conclusion, procedure: this.activityType(),
    } }, quiet()).pipe(tap((u) => this.own(u)));
    return base.pipe(concatMap((u) => this.p()?.isMine
      ? this.api.updatePsychAssessmentComment({ id: a.id, body: { comment: trimOrNull(v.comment), adaptationNotes: trimOrNull(v.notes), version: u.version, procedure: this.activityType() } }, quiet()).pipe(tap((c) => this.own(c)))
      : of(u)));
  }

  protected save(a: PsychAssessmentDto): void {
    if (this.busy() || this.auditError() || this.conflict()) return;
    this.busy.set(true);
    this.persist(a).subscribe({
      next: (u) => { this.busy.set(false); this.draft.markAsPristine(); this.updated.emit(u); this.toast.success(this.i18n.translate('psych.assessments.card.saved')); },
      error: (e: HttpErrorResponse) => { this.busy.set(false); this.failed(e); },
    });
  }

  protected askFinalize(): void {
    if (this.validDraft()) this.panel.set('finalize');
  }

  protected finalize(a: PsychAssessmentDto): void {
    if (this.busy() || this.conflict()) return;
    this.busy.set(true);
    this.persist(a).pipe(concatMap((u) => this.api.finalizePsychAssessment({ id: a.id, body: { version: u.version, procedure: this.activityType() } }, quiet()))).subscribe({
      next: (f) => {
        this.busy.set(false);
        this.own(f);
        this.draft.markAsPristine();
        this.panel.set(null);
        this.updated.emit(f);
        this.toast.success(this.i18n.translate('psych.assessments.card.finalized'));
        focusLater(() => this.result()?.nativeElement, () => this.heading()?.nativeElement);
      },
      error: (e: HttpErrorResponse) => { this.busy.set(false); this.panel.set(null); this.failed(e); },
    });
  }

  protected showComment(a: PsychAssessmentDto): void {
    if (this.p()?.isMine) { this.read(a, null); return; }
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
    this.api.readPsychAssessmentComment({ id: a.id, body: { reason, procedure: this.activityType() } }, quiet()).subscribe({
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

  protected openAmend(): void {
    this.amendForm.reset({ conclusion: this.p()?.conclusion ?? null, notes: '', reason: '' });
    this.keepAmend();
    this.panel.set('amend');
  }

  protected amend(a: PsychAssessmentDto): void {
    if (this.busy() || this.amendConflict()) return;
    const v = this.amendForm.getRawValue();
    if (v.reason.trim().length < REASON_MIN) { this.amendError.set(this.i18n.translate('psych.assessments.card.reasonShort')); return; }
    this.busy.set(true);
    this.api.amendPsychAssessment({ id: a.id, body: {
      conclusion: v.conclusion, adaptationNotes: trimOrNull(v.notes), reason: v.reason.trim(), version: a.version, procedure: this.activityType(),
    } }, quiet()).subscribe({
      next: (u) => {
        this.busy.set(false);
        this.panel.set(null);
        this.updated.emit(u);
        this.comment.set(null);
        this.toast.success(this.i18n.translate('psych.assessments.card.amended'));
        focusLater(() => this.result()?.nativeElement, () => this.heading()?.nativeElement);
      },
      error: (e: HttpErrorResponse) => {
        this.busy.set(false);
        const code = problemCode(e);
        // Форма лишається відкритою з уведеним; картка перечитується, тож повтор іде зі свіжою версією.
        if (e.status === 409) { this.amendError.set(this.i18n.translate('psych.assessments.card.retry')); this.stale.emit(); return; }
        this.amendError.set(code === 'nothing_changed' ? this.i18n.translate('psych.assessments.card.nothingChanged')
          : code === 'reason_required' ? this.i18n.translate('psych.assessments.card.reasonShort')
          : (e.error as { title?: string } | null)?.title ?? e.message);
      },
    });
  }
}
