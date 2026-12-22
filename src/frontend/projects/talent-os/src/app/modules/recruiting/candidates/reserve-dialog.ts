import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { BulkResultDto, CandidateBulkRequest, RecruitingService } from 'api';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { newKey } from '../../hr-events/hr-events-common';

/**
 * Внести в кадровий резерв чи вивести з нього (Q-120): одного кандидата з картки або вибраних у списку. Що робити з активними наймами,
 * обирає людина: режиму за замовчуванням немає (Q-117). Причина виходу необов'язкова.
 */
@Component({
  selector: 'app-reserve-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="('candidates.reserve.' + action() + 'Title') | transloco: { n: ids().length }" [closeLabel]="'app.close' | transloco" (closed)="close()">
      @if (result(); as r) {
        <p data-test="reserve-result">{{ 'candidates.reserve.result' | transloco: { ok: +r.succeeded, total: +r.total } }}</p>
        <ul>@for (m of failures(); track m.code) { <li>{{ m.text }}: {{ m.n }}</li> }</ul>
      } @else {
        @if (bulk()) { <p>{{ 'candidates.reserve.selected' | transloco: { n: ids().length } }}</p> }
        @if (action() === 'enter') {
          <fieldset>
            <legend>{{ 'candidates.reserve.applications' | transloco }}</legend>
            @for (m of modes; track m) {
              <label><input type="radio" name="reserve-mode" [value]="m" [checked]="mode() === m" (change)="mode.set(m)" [attr.data-test]="'reserve-' + m" /> {{ 'candidates.reserve.mode.' + m | transloco }}</label>
            }
          </fieldset>
        } @else {
          <ui-form-field #rs [label]="'candidates.reserve.reason' | transloco" [hint]="'candidates.reserve.reasonHint' | transloco">
            <textarea #t [id]="rs.controlId" rows="3" maxlength="500" (input)="reason.set(t.value)" data-test="reserve-reason"></textarea>
          </ui-form-field>
        }
      }
      <ng-container uiDialogActions>
        @if (result()) {
          <button uiButton variant="primary" type="button" (click)="close()" data-test="reserve-close">{{ 'app.close' | transloco }}</button>
        } @else {
          <button uiButton variant="ghost" type="button" (click)="close()">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="busy() || (action() === 'enter' && !mode())" (click)="confirm()" data-test="reserve-confirm">
            {{ 'candidates.reserve.' + action() | transloco }}
          </button>
        }
      </ng-container>
    </ui-dialog>
  `,
  styles: `
    p { margin: 0; font-size: 13px; } ul { margin: 0; padding-left: 18px; font-size: 13px; }
    fieldset { border: 0; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 8px; font-size: 13px; }
    legend { padding: 0; margin-bottom: 6px; font-weight: 500; }
    label { display: flex; gap: 8px; align-items: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReserveDialog {
  readonly action = input.required<'enter' | 'leave'>();
  readonly ids = input.required<string[]>();
  /** Вибір у списку: масова дія з підсумком по кожному; інакше — дія з картки одного кандидата. */
  readonly bulk = input(false);
  /** Стан резерву змінено — перечитати. */
  readonly done = output<void>();
  readonly closed = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  /** Той самий запит повторюється з тим самим ключем: після обриву зв'язку дія не виконається вдруге. */
  private attempt = { body: '', key: '' };

  protected readonly modes = ['keep_applications', 'close_applications'] as const;
  protected readonly mode = signal<string | null>(null);
  protected readonly reason = signal('');
  protected readonly busy = signal(false);
  protected readonly result = signal<BulkResultDto | null>(null);
  protected readonly failures = computed(() => {
    const r = this.result();
    const by = new Map<string, number>();
    for (const i of r?.items ?? []) if (!i.ok || i.code !== 'ok') by.set(i.code, (by.get(i.code) ?? 0) + 1);
    return [...by].map(([code, n]) => ({ code, n, text: r?.messages[code] ?? code }));
  });

  protected close(): void { this.closed.emit(); }

  protected confirm(): void {
    if (this.busy()) return;
    this.busy.set(true);
    const reason = this.reason().trim() || null;
    const failed = () => this.busy.set(false);
    if (!this.bulk()) {
      const id = this.ids()[0];
      const call = this.action() === 'enter' ? this.api.enterReserve({ id, body: { mode: this.mode() } }) : this.api.leaveReserve({ id, body: { reason } });
      call.subscribe({ next: () => this.finish(), error: failed });
      return;
    }
    const body: CandidateBulkRequest = {
      action: this.action() === 'enter' ? 'move_to_reserve' : 'leave_reserve',
      selection: { ids: this.ids(), viewId: null, q: null, filter: null, expectedTotal: null, excludeIds: null },
      params: { vacancyId: null, stage: null, rejectReason: null, sendLetter: null, reserveMode: this.action() === 'enter' ? this.mode() : null, comment: this.action() === 'leave' ? reason : null },
    };
    const text = JSON.stringify(body);
    if (this.attempt.body !== text) this.attempt = { body: text, key: newKey() };
    this.api.runCandidateBulkAction({ 'Idempotency-Key': this.attempt.key, body }).subscribe({
      next: (r) => {
        this.busy.set(false);
        if (r.items.every((i) => i.ok && i.code === 'ok')) { this.finish(); return; }
        this.result.set(r);
        this.done.emit();
      },
      error: failed,
    });
  }

  private finish(): void {
    this.busy.set(false);
    this.toast.success(this.i18n.translate(`candidates.reserve.${this.action()}Done`));
    this.done.emit();
    this.closed.emit();
  }
}
