import { ChangeDetectionStrategy, Component, ElementRef, effect, inject, input } from '@angular/core';
import { UI_ICONS, type UiIconName } from './icons';

const NS = 'http://www.w3.org/2000/svg';

@Component({
  selector: 'ui-icon',
  template: '',
  styles: ':host{display:inline-flex;flex:none;line-height:0} svg{display:block}',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'aria-hidden': 'true' },
})
export class UiIcon {
  readonly name = input.required<UiIconName>();
  readonly size = input(16);

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  constructor() {
    effect(() => {
      const node = UI_ICONS[this.name()];
      const size = String(this.size());
      const svg = document.createElementNS(NS, 'svg');
      svg.setAttribute('viewBox', '0 0 24 24');
      svg.setAttribute('width', size);
      svg.setAttribute('height', size);
      svg.setAttribute('fill', 'none');
      svg.setAttribute('stroke', 'currentColor');
      svg.setAttribute('stroke-width', '2');
      svg.setAttribute('stroke-linecap', 'round');
      svg.setAttribute('stroke-linejoin', 'round');
      for (const [tag, attrs] of node) {
        const el = document.createElementNS(NS, tag);
        for (const [k, v] of Object.entries(attrs)) {
          if (v !== undefined) el.setAttribute(k, String(v));
        }
        svg.appendChild(el);
      }
      this.host.replaceChildren(svg);
    });
  }
}
