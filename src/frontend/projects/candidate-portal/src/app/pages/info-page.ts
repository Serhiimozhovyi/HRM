import { ChangeDetectionStrategy, Component } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { PageShell } from './page-shell';

@Component({
  selector: 'portal-bye-page',
  imports: [PageShell, TranslocoPipe],
  template: `
    <portal-page-shell [brand]="'app.name' | transloco">
      <section class="card" data-test="bye">
        <h1>{{ 'bye.title' | transloco }}</h1>
        <p>{{ 'bye.text' | transloco }}</p>
      </section>
    </portal-page-shell>
  `,
  styles: `.card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 24px; display: flex; flex-direction: column; gap: 10px; } h1 { font-size: 18px; } p { color: var(--ui-ink-2); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ByePage {}

/** Адреса без токена: підказка відкрити посилання з листа. */
@Component({
  selector: 'portal-no-link-page',
  imports: [PageShell, TranslocoPipe],
  template: `
    <portal-page-shell [brand]="'app.name' | transloco">
      <section class="card" data-test="no-link">
        <h1>{{ 'noLink.title' | transloco }}</h1>
        <p>{{ 'noLink.text' | transloco }}</p>
      </section>
    </portal-page-shell>
  `,
  styles: `.card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 24px; display: flex; flex-direction: column; gap: 10px; } h1 { font-size: 18px; } p { color: var(--ui-ink-2); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NoLinkPage {}
