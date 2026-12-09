import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'ui-page-header',
  template: `
    <div class="text">
      @if (crumbs()) { <div class="crumbs">{{ crumbs() }}</div> }
      <h1>{{ title() }}</h1>
      @if (subtitle()) { <p class="sub">{{ subtitle() }}</p> }
    </div>
    <div class="actions"><ng-content /></div>
  `,
  styles: `
    :host { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
    .text { flex: 1; min-width: 0; }
    .crumbs { font-size: 12px; color: var(--ui-mute); margin-bottom: 4px; }
    h1 { font-size: 18px; letter-spacing: -0.01em; font-weight: 600; }
    .sub { color: var(--ui-mute); font-size: 13px; }
    .actions { display: flex; gap: 8px; align-items: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiPageHeader {
  readonly title = input.required<string>();
  readonly subtitle = input('');
  readonly crumbs = input('');
}
