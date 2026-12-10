import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ExitCardDto, ExitReferenceDto, OffboardingService } from 'api';
import { UiButton, UiDialog, UiFormField } from 'ui';
import { trimOrNull } from '../../common';

/** Причина звільнення (крок «Кадровик»): категорія, причина з довідника, підстава за КЗпП і коментар. */
@Component({
  selector: 'app-exit-reason-dialog',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField],
  template: `
    <ui-dialog [title]="'offboarding.reason.editTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <div class="form">
        <ui-form-field #ct [label]="'offboarding.reason.category' | transloco" [required]="true" [error]="missing() ? ('app.required' | transloco) : ''">
          <select [id]="ct.controlId" (change)="setCategory($any($event.target).value)" data-test="reason-category">
            <option value="">—</option>
            @for (c of reference().categories; track c) { <option [value]="c" [selected]="c === category()">{{ 'offboarding.categories.' + c | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #cd [label]="'offboarding.reason.code' | transloco">
          <select [id]="cd.controlId" (change)="code.set($any($event.target).value)" data-test="reason-code">
            <option value="">—</option>
              @for (r of reasonsShown(); track r.code) { <option [value]="r.code" [selected]="r.code === code()">{{ r.title }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #lb [label]="'offboarding.reason.legalBasis' | transloco" [hint]="'offboarding.reason.legalBasisHint' | transloco">
          <select [id]="lb.controlId" (change)="legalBasis.set($any($event.target).value)" data-test="reason-basis">
            <option value="">—</option>
              @for (b of reference().legalBases; track b.code) { <option [value]="b.code" [selected]="b.code === legalBasis()">{{ b.title }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #cm [label]="'offboarding.reason.comment' | transloco" [hint]="'offboarding.reason.commentHint' | transloco">
          <textarea [id]="cm.controlId" rows="3" maxlength="2000" [value]="comment()" (input)="comment.set($any($event.target).value)" data-test="reason-comment"></textarea>
        </ui-form-field>
      </div>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="reason-save">{{ 'app.save' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.form { display: flex; flex-direction: column; gap: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitReasonDialog implements OnInit {
  readonly card = input.required<ExitCardDto>();
  readonly reference = input.required<ExitReferenceDto>();

  readonly saved = output<ExitCardDto>();
  readonly closed = output<void>();

  private readonly api = inject(OffboardingService);
  protected readonly category = signal('');
  protected readonly code = signal('');
  protected readonly legalBasis = signal('');
  protected readonly comment = signal('');
  protected readonly missing = signal(false);
  protected readonly busy = signal(false);
  protected readonly reasonsShown = computed(() => this.reference().reasons.filter((r) => !this.category() || r.category === this.category()));

  ngOnInit(): void {
    const c = this.card();
    this.category.set(c.reasonCategory ?? '');
    this.code.set(c.reasonCode ?? '');
    this.legalBasis.set(c.legalBasis ?? '');
    this.comment.set(c.reasonComment ?? '');
  }

  protected setCategory(v: string): void {
    this.category.set(v);
    const current = this.reference().reasons.find((r) => r.code === this.code());
    if (current && v && current.category !== v) this.code.set('');
  }

  protected submit(): void {
    this.missing.set(!this.category());
    if (this.missing() || this.busy()) return;
    this.busy.set(true);
    this.api.setExitReason({
      id: this.card().id,
      body: {
        category: this.category(), code: trimOrNull(this.code()), legalBasis: trimOrNull(this.legalBasis()), comment: trimOrNull(this.comment()),
      },
    }).subscribe({ next: (c) => { this.busy.set(false); this.saved.emit(c); }, error: () => this.busy.set(false) });
  }
}
