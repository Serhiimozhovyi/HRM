import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/** Оболонка сторінки кандидата: назва, вузька картка по центру, відступи під телефон. */
@Component({
  selector: 'portal-page-shell',
  template: `
    <header class="top"><span class="brand">{{ brand() }}</span><span class="slot"><ng-content select="[portalTop]" /></span></header>
    <main [class.wide]="wide()"><ng-content /></main>
  `,
  styles: `
    :host { display: block; min-height: 100vh; background: var(--ui-bg-3); }
    .top { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 12px 20px; background: var(--ui-bg); border-bottom: 1px solid var(--ui-line); }
    .brand { font-weight: 600; font-size: 15px; letter-spacing: -0.01em; }
    .slot { display: flex; gap: 8px; align-items: center; }
    main { max-width: 520px; margin: 32px auto; padding: 0 16px; }
    main.wide { max-width: 1040px; }
    @media (max-width: 640px) { .top { padding: 10px 14px; } main { margin: 16px auto; padding: 0 12px; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PageShell {
  readonly brand = input.required<string>();
  readonly wide = input(false);
}
