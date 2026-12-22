import { ChangeDetectionStrategy, Component, DestroyRef, inject, input, output } from '@angular/core';

/** Пауза після останньої літери, перш ніж шукати, мс. */
export const SEARCH_DELAY = 300;

/** Поле пошуку списку: шукає саме, щойно людина перестала друкувати; Enter — одразу. Те саме значення двічі не надсилається. */
@Component({
  selector: 'app-search-field',
  template: `<input type="search" [value]="value()" [placeholder]="label()" [attr.aria-label]="label()" maxlength="100" autocomplete="off" data-test="search"
                    (input)="type($any($event.target).value)" (keydown.enter)="$event.preventDefault(); flush($any($event.target).value)" />`,
  styles: `input { width: 280px; height: 32px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SearchField {
  readonly label = input.required<string>();
  readonly value = input('');
  readonly searched = output<string>();

  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor() { inject(DestroyRef).onDestroy(() => clearTimeout(this.timer)); }

  protected type(v: string): void {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => this.flush(v), SEARCH_DELAY);
  }

  protected flush(v: string): void {
    clearTimeout(this.timer);
    const q = v.trim();
    if (q !== this.value()) this.searched.emit(q);
  }
}
