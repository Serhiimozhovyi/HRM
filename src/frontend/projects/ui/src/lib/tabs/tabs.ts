import { ChangeDetectionStrategy, Component, ElementRef, inject, input, output } from '@angular/core';

export interface UiTab {
  key: string;
  label: string;
  /** Кількість праворуч від назви; 0 і порожнє не показуються. */
  count?: number | null;
}

/**
 * Вкладки сторінки чи панелі: стрілки, Home і End перемикають (за зразком WAI-ARIA Tabs), Tab веде у вміст.
 * Вміст малює сторінка: `role="tabpanel"`, `id="<idPrefix>-panel-<key>"`, `aria-labelledby="<idPrefix>-tab-<key>"`.
 */
@Component({
  selector: 'ui-tabs',
  template: `
    <div class="tabs" role="tablist" [attr.aria-label]="label()">
      @for (t of tabs(); track t.key) {
        <button type="button" role="tab" [id]="idPrefix() + '-tab-' + t.key" [attr.aria-selected]="t.key === selected()" [attr.aria-controls]="idPrefix() + '-panel-' + t.key"
                [attr.tabindex]="t.key === selected() ? 0 : -1" [attr.data-test]="'tab-' + t.key" (click)="pick(t.key)" (keydown)="key($event)">
          {{ t.label }}@if (t.count) { <span class="cnt">{{ t.count }}</span> }
        </button>
      }
    </div>
  `,
  styles: `
    .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--ui-line); }
    button { border: 0; background: none; padding: 8px 12px; margin-bottom: -1px; cursor: pointer; font: 500 13px var(--ui-sans); color: var(--ui-mute); border-bottom: 2px solid transparent; white-space: nowrap; border-radius: 6px 6px 0 0; }
    button:hover { color: var(--ui-ink); }
    button[aria-selected='true'] { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
    .cnt { margin-left: 4px; font: 11px var(--ui-mono); color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiTabs {
  readonly tabs = input.required<readonly UiTab[]>();
  readonly selected = input.required<string>();
  readonly label = input<string | null>(null);
  readonly idPrefix = input('ui');
  readonly selectedChange = output<string>();

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  protected pick(key: string): void { if (key !== this.selected()) this.selectedChange.emit(key); }

  protected key(e: KeyboardEvent): void {
    const list = this.tabs();
    const i = list.findIndex((t) => t.key === this.selected());
    const next = { ArrowRight: i + 1, ArrowLeft: i - 1, Home: 0, End: list.length - 1 }[e.key];
    if (next === undefined || !list.length) return;
    e.preventDefault();
    const k = (next + list.length) % list.length;
    this.pick(list[k].key);
    this.host.querySelectorAll<HTMLElement>('[role=tab]')[k]?.focus();
  }
}
