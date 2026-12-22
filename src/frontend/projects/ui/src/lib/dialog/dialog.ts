import { A11yModule } from '@angular/cdk/a11y';
import { ChangeDetectionStrategy, Component, ElementRef, input, output, viewChild } from '@angular/core';
import { UiIcon } from '../icon/icon';
import { reclaimFocus } from '../modal-focus';

let nextId = 0;

/**
 * Модальне вікно: затемнення, `role="dialog"`, пастка фокуса (CDK), закриття по Esc і кліку на тло.
 * Вміст проєктується; кнопки дій — у слоті `[uiDialogActions]`.
 */
@Component({
  selector: 'ui-dialog',
  host: { '(document:keydown)': 'lost($event)' },
  imports: [A11yModule, UiIcon],
  template: `
    <div class="backdrop" role="presentation" (click)="closed.emit()" (keydown.escape)="closed.emit()"></div>
    <section #panel tabindex="-1" class="panel" role="dialog" aria-modal="true" [attr.aria-labelledby]="titleId"
             cdkTrapFocus [cdkTrapFocusAutoCapture]="true" (keydown.escape)="closed.emit()">
      <header>
        <h2 [id]="titleId">{{ title() }}</h2>
        <button type="button" class="x" [attr.aria-label]="closeLabel()" (click)="closed.emit()"><ui-icon name="x" /></button>
      </header>
      <div class="body"><ng-content /></div>
      <footer><ng-content select="[uiDialogActions]" /></footer>
    </section>
  `,
  styles: `
    :host { position: fixed; inset: 0; z-index: 50; display: grid; place-items: center; }
    .backdrop { position: absolute; inset: 0; background: var(--ui-scrim); }
    .panel { position: relative; width: min(560px, calc(100vw - 48px)); max-height: calc(100vh - 48px); overflow: auto;
      background: var(--ui-bg); border-radius: var(--ui-r-2); box-shadow: var(--ui-shadow-pop); display: flex; flex-direction: column; }
    .panel:focus { outline: none; }
    header { display: flex; align-items: center; padding: 14px 16px; border-bottom: 1px solid var(--ui-line); }
    h2 { font-size: 15px; font-weight: 600; flex: 1; }
    .x { border: 0; background: none; cursor: pointer; color: var(--ui-mute); padding: 4px; border-radius: 6px; }
    .x:hover { background: var(--ui-hover); }
    .body { padding: 16px; display: flex; flex-direction: column; gap: 12px; }
    footer { display: flex; justify-content: flex-end; gap: 8px; padding: 12px 16px; border-top: 1px solid var(--ui-line); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiDialog {
  readonly title = input.required<string>();
  readonly closeLabel = input('Закрити');
  readonly closed = output<void>();
  protected readonly titleId = `ui-dialog-${nextId++}`;
  private readonly panel = viewChild.required<ElementRef<HTMLElement>>('panel');

  protected lost(e: KeyboardEvent): void { if (reclaimFocus(this.panel().nativeElement, e) && e.key === 'Escape') this.closed.emit(); }
}
