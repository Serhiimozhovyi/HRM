import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ExitCardDto, OffboardingService } from 'api';
import { UiButton, UiDialog, UiFormField, UiDateInput } from 'ui';
import { PersonPicker } from '../../person-picker';

/** Зміна останнього дня, дати заяви, керівника й облікового запису працівника (з контролем версії). Зміна дня перераховує строки пунктів. */
@Component({
  selector: 'app-exit-edit-dialog',
  imports: [UiDateInput, TranslocoPipe, UiDialog, UiButton, UiFormField, PersonPicker],
  template: `
    <ui-dialog [title]="'offboarding.edit.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <div class="form">
        <ui-form-field #ld [label]="'offboarding.edit.lastDay' | transloco" [required]="true" [hint]="'offboarding.edit.lastDayHint' | transloco"
                       [error]="missing() ? ('app.required' | transloco) : ''">
          <ui-date-input [inputId]="ld.controlId" [value]="lastDay()" (valueChange)="lastDay.set($event)" data-test="edit-last-day" />
        </ui-form-field>
        <ui-form-field #nd [label]="'offboarding.edit.noticeDate' | transloco">
          <ui-date-input [inputId]="nd.controlId" [value]="noticeDate()" (valueChange)="noticeDate.set($event)" data-test="edit-notice" />
        </ui-form-field>
        <app-person-picker [label]="'offboarding.edit.manager' | transloco" [hint]="'offboarding.edit.managerHint' | transloco"
                           [name]="card().managerName ?? ''" [(userId)]="managerUserId" />
        @if (!card().accountDeactivatedAt) {
          <app-person-picker [label]="'offboarding.edit.leaver' | transloco" [hint]="'offboarding.edit.leaverHint' | transloco"
                             [name]="card().leaverUserName ?? ''" [(userId)]="leaverUserId" data-test="edit-leaver" />
        }
      </div>
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="submit()" data-test="edit-save">{{ 'app.save' | transloco }}</button>
      </ng-container>
    </ui-dialog>
  `,
  styles: `.form { display: flex; flex-direction: column; gap: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitEditDialog implements OnInit {
  readonly card = input.required<ExitCardDto>();
  readonly saved = output<ExitCardDto>();
  readonly closed = output<void>();

  private readonly api = inject(OffboardingService);
  protected readonly lastDay = signal('');
  protected readonly noticeDate = signal('');
  protected readonly managerUserId = signal<string | null>(null);
  protected readonly leaverUserId = signal<string | null>(null);
  protected readonly missing = signal(false);
  protected readonly busy = signal(false);

  ngOnInit(): void {
    const c = this.card();
    this.lastDay.set(c.lastDay);
    this.noticeDate.set(c.noticeDate ?? '');
    this.managerUserId.set(c.managerUserId);
    this.leaverUserId.set(c.leaverUserId);
  }

  protected submit(): void {
    this.missing.set(!this.lastDay());
    if (this.missing() || this.busy()) return;
    this.busy.set(true);
    this.api.updateExitCase({
      id: this.card().id,
      body: { version: this.card().version, lastDay: this.lastDay(), noticeDate: this.noticeDate() || null, managerUserId: this.managerUserId(),
        // null — обліковий запис не змінюється (сервер не дає його скинути).
        leaverUserId: this.leaverUserId() !== this.card().leaverUserId ? this.leaverUserId() : null },
    }).subscribe({ next: (c) => { this.busy.set(false); this.saved.emit(c); }, error: () => this.busy.set(false) });
  }
}
