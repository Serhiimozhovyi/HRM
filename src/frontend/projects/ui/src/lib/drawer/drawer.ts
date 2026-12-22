import { A11yModule } from '@angular/cdk/a11y';
import { ChangeDetectionStrategy, Component, ElementRef, input, output, viewChild } from '@angular/core';
import { UiIcon } from '../icon/icon';
import { reclaimFocus } from '../modal-focus';

let nextId = 0;

/** Клавіша з поля введення не є командою панелі (J/K у тексті коментаря — це просто літери). */
function fromField(e: KeyboardEvent): boolean {
  const t = e.target as HTMLElement | null;
  return !!t && (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName));
}

/**
 * Бічна панель (640 px праворуч) для швидкого перегляду запису зі списку чи дошки.
 * `role="dialog"`, пастка фокуса (CDK), Esc і клік на тло закривають; J/K або кнопки ↑/↓ — попередній/наступний запис.
 * Позиція («3 з 12») оголошується зчитувачу екрана. Слоти: `[uiDrawerHead]` — дії в заголовку,
 * вміст — тіло, `[uiDrawerActions]` — нижня панель дій.
 */
@Component({
  selector: 'ui-drawer',
  host: { '(document:keydown)': 'lost($event)' },
  imports: [A11yModule, UiIcon],
  template: `
    <div class="scrim" role="presentation" (click)="closed.emit()"></div>
    <section #panel tabindex="-1" class="panel" role="dialog" aria-modal="true" [attr.aria-labelledby]="titleId" [style.width.px]="width()"
             cdkTrapFocus [cdkTrapFocusAutoCapture]="true" (keydown)="key($event)" data-test="drawer">
      <header>
        <div class="ttl">
          <h2 [id]="titleId">{{ title() }}</h2>
          @if (subtitle()) { <p class="sub">{{ subtitle() }}</p> }
        </div>
        <ng-content select="[uiDrawerHead]" />
        @if (position()) {
          <div class="nav">
            <button type="button" class="ib" [disabled]="!canPrev()" (click)="prev.emit()" [attr.aria-label]="prevLabel()" [attr.title]="prevLabel() + ' (K)'" data-test="drawer-prev">
              <ui-icon name="chevron-up" [size]="16" />
            </button>
            <span class="pos" aria-live="polite" data-test="drawer-pos">{{ position() }}</span>
            <button type="button" class="ib" [disabled]="!canNext()" (click)="next.emit()" [attr.aria-label]="nextLabel()" [attr.title]="nextLabel() + ' (J)'" data-test="drawer-next">
              <ui-icon name="chevron-down" [size]="16" />
            </button>
          </div>
        }
        <button type="button" class="ib" [attr.aria-label]="closeLabel()" [attr.title]="closeLabel() + ' (Esc)'" (click)="closed.emit()" data-test="drawer-close">
          <ui-icon name="x" />
        </button>
      </header>
      <div class="body"><ng-content /></div>
      <footer><ng-content select="[uiDrawerActions]" /></footer>
    </section>
  `,
  styles: `
    :host { position: fixed; inset: 0; z-index: 40; display: flex; justify-content: flex-end; }
    .scrim { position: absolute; inset: 0; background: var(--ui-scrim-soft); }
    .panel { position: relative; max-width: calc(100vw - 48px); height: 100%; background: var(--ui-bg); box-shadow: var(--ui-shadow-pop);
      border-left: 1px solid var(--ui-line); display: flex; flex-direction: column; animation: ui-drawer-in 180ms ease-out; }
    .panel:focus { outline: none; }
    header { display: flex; align-items: flex-start; gap: 8px; padding: 14px 16px; border-bottom: 1px solid var(--ui-line); }
    .ttl { flex: 1; min-width: 0; }
    h2 { font-size: 16px; font-weight: 600; margin: 0; overflow-wrap: anywhere; }
    .sub { margin: 2px 0 0; font-size: 12px; color: var(--ui-mute); }
    .nav { display: flex; align-items: center; gap: 2px; }
    .pos { font: 11px var(--ui-mono); color: var(--ui-mute); min-width: 52px; text-align: center; }
    .ib { border: 0; background: none; cursor: pointer; color: var(--ui-mute); width: 32px; height: 32px; display: grid; place-items: center; border-radius: 6px; }
    .ib:hover:not(:disabled) { background: var(--ui-hover); color: var(--ui-ink); }
    .ib:disabled { opacity: 0.35; cursor: default; }
    .body { flex: 1; overflow: auto; padding: 16px; display: flex; flex-direction: column; gap: 14px; }
    footer { display: flex; gap: 8px; flex-wrap: wrap; padding: 12px 16px; border-top: 1px solid var(--ui-line); }
    footer:empty { display: none; }
    @keyframes ui-drawer-in { from { transform: translateX(24px); opacity: 0; } to { transform: none; opacity: 1; } }
    @media (prefers-reduced-motion: reduce) { .panel { animation: none; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiDrawer {
  readonly title = input.required<string>();
  readonly subtitle = input<string | null>(null);
  /** Текст позиції в наборі («3 з 12»); без нього стрілок немає. */
  readonly position = input<string | null>(null);
  readonly canPrev = input(false);
  readonly canNext = input(false);
  readonly width = input(640);
  readonly closeLabel = input('Закрити');
  readonly prevLabel = input('Попередній');
  readonly nextLabel = input('Наступний');
  readonly closed = output<void>();
  readonly prev = output<void>();
  readonly next = output<void>();
  protected readonly titleId = `ui-drawer-${nextId++}`;

  private readonly panel = viewChild.required<ElementRef<HTMLElement>>('panel');

  protected lost(e: KeyboardEvent): void { if (reclaimFocus(this.panel().nativeElement, e)) this.key(e); }

  protected key(e: KeyboardEvent): void {
    if (e.key === 'Escape') { e.stopPropagation(); this.closed.emit(); return; }
    if (e.ctrlKey || e.metaKey || e.altKey || fromField(e)) return;
    const k = e.key.toLowerCase();
    if ((k === 'j' || k === 'о') && this.canNext()) { e.preventDefault(); this.next.emit(); }
    if ((k === 'k' || k === 'л') && this.canPrev()) { e.preventDefault(); this.prev.emit(); }
  }
}
