import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoPipe } from '@jsverse/transloco';
import { ApplicationDto, LetterPreviewDto, RecruitingService, StageDto } from 'api';
import { EMPTY, catchError, switchMap, of } from 'rxjs';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { HttpContext } from '@angular/common/http';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';

export const REJECTED_STAGE = 'rejected';

/** Ключ пояснення помилки переходу; null — пояснення дає загальний toast. */
export function moveErrorKey(e: HttpErrorResponse): string | null {
  if (e.status === 422 && (e.error as { code?: string } | null)?.code === 'psych_responsibility_required') return 'psych_responsibility_required';
  if (e.status === 403) return 'forbidden';
  if (e.status === 503) return 'unavailable';
  return null;
}

/**
 * Діалог переходу заявки на інший етап: коментар, причина відмови (обов'язкова для `rejected`),
 * прапорець «надіслати лист кандидату» з переглядом тексту листа.
 */
@Component({
  selector: 'app-move-dialog',
  imports: [ReactiveFormsModule, TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'move.title' | transloco: { name: candidateName() }" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <form id="move-form" [formGroup]="form" (ngSubmit)="submit()" novalidate>
        <ui-form-field #st [label]="'move.stage' | transloco" [required]="true">
          <select [id]="st.controlId" formControlName="stage">
            @for (s of targets(); track s.code) {
              <option [value]="s.code">{{ s.name }}</option>
            }
          </select>
        </ui-form-field>

        @if (isRejected()) {
          <ui-form-field #rr [label]="'move.rejectReason' | transloco" [required]="true"
                         [error]="reasonInvalid() ? ('move.rejectReasonRequired' | transloco) : ''">
            <textarea [id]="rr.controlId" formControlName="rejectReason" rows="2" data-test="reject-reason"></textarea>
          </ui-form-field>
        }

        <ui-form-field #cm [label]="'move.comment' | transloco">
          <textarea [id]="cm.controlId" formControlName="comment" rows="2"></textarea>
        </ui-form-field>

        @if (stage()?.hasLetter) {
          <div class="letter">
            <label class="check">
              <input type="checkbox" formControlName="sendLetter" data-test="send-letter" />
              {{ 'move.sendLetter' | transloco }}
            </label>
            @if (preview(); as p) {
              @if (!p.hasTemplate) {
                <p class="ui-mute">{{ 'move.noTemplate' | transloco }}</p>
              } @else if (!p.candidateHasEmail) {
                <p class="ui-mute">{{ 'move.noEmail' | transloco }}</p>
              } @else {
                <div class="preview" data-test="letter-preview">
                  <strong>{{ p.subject }}</strong>
                  <pre>{{ p.body }}</pre>
                </div>
              }
            }
          </div>
        }
      </form>
      @if (psychError(); as pe) {
        <p id="move-psych-error" class="err" role="alert" data-test="move-psych-error">{{ 'move.psychError.' + pe | transloco }}</p>
      }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="submit" form="move-form" [disabled]="busy()" [attr.aria-describedby]="psychError() ? 'move-psych-error' : null" data-test="move-confirm">
          {{ 'move.confirm' | transloco }}
        </button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `
    form { display: flex; flex-direction: column; gap: 12px; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .letter { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 10px 12px; background: var(--ui-bg-2); display: flex; flex-direction: column; gap: 8px; }
    .preview { font-size: 12px; }
    .err { margin: 0; padding: 8px 12px; border: 1px solid var(--ui-bad); border-radius: var(--ui-r); font-size: 13px; }
    pre { white-space: pre-wrap; font: 12px/1.5 var(--ui-sans); margin: 4px 0 0; color: var(--ui-ink-2); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MoveDialog implements OnInit {
  readonly applicationId = input.required<string>();
  readonly candidateName = input.required<string>();
  readonly currentStage = input.required<string>();
  readonly stages = input.required<StageDto[]>();
  readonly initialStage = input<string | null>(null);
  /** Версія етапу найму, яку бачив користувач: застаріла дає 409 `application_version_conflict`. */
  readonly version = input<number | string | null | undefined>(undefined);

  readonly moved = output<ApplicationDto>();
  readonly closed = output<void>();
  /** Помилка запису: діалог лишається відкритим з введеним, батько вирішує, чи перечитати стан (409). */
  readonly failed = output<HttpErrorResponse>();

  private readonly api = inject(RecruitingService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly toast = inject(UiToastService);

  protected readonly form = new FormGroup({
    stage: new FormControl('', { nonNullable: true }),
    comment: new FormControl('', { nonNullable: true }),
    rejectReason: new FormControl('', { nonNullable: true }),
    sendLetter: new FormControl(false, { nonNullable: true }),
  });
  protected readonly busy = signal(false);
  protected readonly preview = signal<LetterPreviewDto | null>(null);
  protected readonly reasonInvalid = signal(false);
  /** Пояснення помилки переходу (F-702): 422 відповідальність, 403, 503 — діалог лишається відкритим. */
  protected readonly psychError = signal<string | null>(null);

  private readonly stageCode = toSignal(this.form.controls.stage.valueChanges, { initialValue: '' });
  protected readonly targets = computed(() => this.stages().filter((s) => s.code !== this.currentStage()));
  protected readonly stage = computed(() => this.stages().find((s) => s.code === this.stageCode()) ?? null);
  protected readonly isRejected = computed(() => this.stageCode() === REJECTED_STAGE);

  ngOnInit(): void {
    this.form.controls.stage.valueChanges.pipe(
      switchMap((code) => {
        this.preview.set(null);
        this.form.controls.sendLetter.setValue(false);
        this.reasonInvalid.set(false);
        const s = this.stages().find((x) => x.code === code);
        if (!s?.hasLetter) return of(null);
        return this.api.previewLetter({ id: this.applicationId(), stage: code }).pipe(catchError(() => EMPTY));
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((p) => {
      this.preview.set(p);
      // За замовчуванням лист надсилаємо, якщо є шаблон і email кандидата.
      this.form.controls.sendLetter.setValue(!!p && p.hasTemplate && p.candidateHasEmail);
    });

    this.form.controls.stage.setValue(this.initialStage() ?? this.nextStage());
  }

  /** Без вибраного етапу пропонуємо наступний за поточним (не відмову й не крок назад). */
  private nextStage(): string {
    const all = this.stages();
    const at = all.findIndex((s) => s.code === this.currentStage());
    return (all.slice(at + 1).find((s) => s.code !== REJECTED_STAGE) ?? this.targets()[0])?.code ?? '';
  }

  protected submit(): void {
    if (this.busy()) return;
    const v = this.form.getRawValue();
    if (!v.stage) return;
    this.psychError.set(null);
    const reject = v.stage === REJECTED_STAGE;
    if (reject && !v.rejectReason.trim()) {
      this.reasonInvalid.set(true);
      return;
    }
    const p = this.preview();
    const canSend = !!p && p.hasTemplate && p.candidateHasEmail;
    this.busy.set(true);
    this.api.moveApplication({
      id: this.applicationId(),
      body: {
        stage: v.stage,
        comment: v.comment.trim() || null,
        rejectReason: reject ? v.rejectReason.trim() : null,
        sendLetter: canSend && v.sendLetter,
        version: this.version() ?? null,
      },
    }, new HttpContext().set(SILENT_ERRORS, true)).subscribe({
      next: (a) => { this.busy.set(false); this.moved.emit(a); },
      error: (e: HttpErrorResponse) => {
        this.busy.set(false);
        const key = moveErrorKey(e);
        this.psychError.set(key);
        // Пояснені коди — лише в діалозі (без подвійного toast); інші — toast із title, як у перехоплювача.
        if (!key) this.toast.error((e.error as { title?: string } | null)?.title ?? e.message);
        this.failed.emit(e);
      },
    });
  }
}
