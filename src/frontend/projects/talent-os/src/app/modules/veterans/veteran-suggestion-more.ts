import { ChangeDetectionStrategy, Component, effect, inject, input, output, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranSuggestionPersonDto, VeteransService } from 'api';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from '../hr-control/control-common';
import { DISMISS_REASONS, deskError } from './veterans-desk';

/** Пропозиція з військового обліку: показати людину (лише на кнопку, перегляд пишеться в журнал доступу) і відхилити з причиною. */
@Component({
  selector: 'app-veteran-suggestion-more',
  imports: [TranslocoPipe, UiButton, UiDialog, UiFormField],
  template: `
    @if (person(); as p) {
      <p data-test="suggestion-person"><strong>{{ p.fullName }}</strong><br />{{ about(p) }}</p>
    }
    <div class="row">
      @if (canReveal && !person()) { <button uiButton size="sm" type="button" [disabled]="busy()" (click)="reveal()" data-test="suggestion-reveal">{{ 'veteransDesk.person.show' | transloco }}</button> }
      <button uiButton size="sm" variant="ghost" type="button" (click)="asking.set(true)" data-test="suggestion-dismiss">{{ 'veteransDesk.suggestion.dismiss' | transloco }}</button>
    </div>
    @if (error() && !asking()) { <p class="err" role="alert">{{ error() }}</p> }
    @if (asking()) {
      <ui-dialog [title]="'veteransDesk.suggestion.dismissTitle' | transloco" (closed)="asking.set(false)">
        <p>{{ 'veteransDesk.suggestion.dismissText' | transloco }}</p>
        <ui-form-field #r [label]="'veteransDesk.suggestion.reason' | transloco" [required]="true">
          <select [id]="r.controlId" (change)="reason.set($any($event.target).value)" data-test="dismiss-reason">
            <option value="" disabled [selected]="!reason()">{{ 'veteransDesk.choose' | transloco }}</option>
            @for (x of reasons; track x) { <option [value]="x" [selected]="x === reason()">{{ 'veteransDesk.dismissReasons.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (error()) { <p class="err" role="alert" data-test="dismiss-error">{{ error() }}</p> }
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="asking.set(false)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy() || !reason()" (click)="dismiss()" data-test="dismiss-confirm">{{ 'veteransDesk.suggestion.dismiss' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: `:host { display: flex; flex-direction: column; gap: 8px; } .row { display: flex; gap: 8px; } p { margin: 0; } .err { color: var(--ui-bad); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranSuggestionMore {
  readonly suggestionId = input.required<string>();
  readonly dismissed = output<void>();
  private readonly api = inject(VeteransService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly canReveal = inject(AuthService).hasPermission(PERMISSIONS.veteransCaseReveal);
  protected readonly reasons = DISMISS_REASONS;
  protected readonly person = signal<VeteranSuggestionPersonDto | null>(null);
  protected readonly asking = signal(false);
  protected readonly reason = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  constructor() {
    // Панель гортає пропозиції в тому самому компоненті: ім'я попередньої людини не лишається.
    effect(() => { this.suggestionId(); untracked(() => { this.person.set(null); this.asking.set(false); this.reason.set(''); this.busy.set(false); this.error.set(''); }); });
  }

  protected about(p: VeteranSuggestionPersonDto): string { return [p.positionName, p.departmentName, p.workEmail].filter(Boolean).join(' · '); }

  protected reveal(): void {
    if (this.busy()) return;
    const id = this.suggestionId();
    this.busy.set(true);
    this.error.set('');
    this.api.readVeteranSuggestionPerson({ id }, quiet()).subscribe({
      next: (p) => { if (id === this.suggestionId()) { this.busy.set(false); this.person.set(p); } },
      error: (e: unknown) => this.fail(id, e),
    });
  }

  protected dismiss(): void {
    if (this.busy() || !this.reason()) return;
    const id = this.suggestionId();
    this.busy.set(true);
    this.error.set('');
    this.api.dismissVeteranSuggestion({ id, body: { reason: this.reason() } }, quiet()).subscribe({
      next: () => {
        this.toast.success(this.i18n.translate('veteransDesk.suggestion.done'));
        if (id === this.suggestionId()) { this.busy.set(false); this.asking.set(false); this.dismissed.emit(); }
      },
      error: (e: unknown) => this.fail(id, e),
    });
  }

  private fail(id: string, e: unknown): void {
    if (id !== this.suggestionId()) return;
    this.busy.set(false);
    this.error.set(deskError(this.i18n, e));
  }
}
