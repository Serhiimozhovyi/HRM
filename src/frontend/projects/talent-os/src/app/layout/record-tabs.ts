import { ChangeDetectionStrategy, Component, computed, effect, inject, ElementRef } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiIcon } from 'ui';
import { NavModel } from './nav-model';
import { Workspace } from './workspace';

/** Верхня смуга: розділ (повертає в список із тими самими фільтрами) і вкладки відкритих карток. */
@Component({
  selector: 'app-record-tabs',
  imports: [RouterLink, TranslocoPipe, UiIcon],
  template: `
    @if (section(); as s) {
      <a class="sec" [routerLink]="s.path" [queryParams]="s.query" data-test="section-crumb"><ui-icon [name]="s.icon" />{{ s.label }}</a>
    }
    @if (ws.tabs().length) {
      <nav class="tabs" [attr.aria-label]="'nav.tabs.label' | transloco">
        @for (t of ws.tabs(); track t.path) {
          @let name = t.title || ('nav.tabs.loading' | transloco);
          <div class="tab" [class.on]="t.path === ws.current()" (auxclick)="aux($event, t.path)" data-test="record-tab">
            <a [routerLink]="link(t.url).path" [queryParams]="link(t.url).query" [attr.title]="name" [attr.aria-current]="t.path === ws.current() ? 'page' : null"><ui-icon [name]="t.icon" [size]="14" /><span>{{ name }}</span></a>
            <button type="button" (click)="ws.close(t.path)" [attr.aria-label]="'nav.tabs.close' | transloco: { title: name }" data-test="record-tab-close"><ui-icon name="x" [size]="13" /></button>
          </div>
        }
      </nav>
    }
  `,
  styles: `
    :host { flex: 1; min-width: 0; display: flex; align-items: center; gap: 10px; }
    .sec { flex: none; display: flex; align-items: center; gap: 7px; font-size: 13px; font-weight: 500; color: var(--ui-ink-2); text-decoration: none; padding: 4px 8px; margin-left: -8px; border-radius: 6px; }
    .sec:hover { background: var(--ui-hover); color: var(--ui-ink); }
    .tabs { flex: 1; min-width: 0; display: flex; gap: 4px; padding-left: 10px; border-left: 1px solid var(--ui-line); }
    .tab { display: flex; align-items: center; flex: 0 1 190px; min-width: 44px; height: 30px; border-radius: 7px; color: var(--ui-mute); }
    .tab:hover { background: var(--ui-hover); }
    .tab.on { background: var(--ui-bg-3); color: var(--ui-ink); }
    .tab a { flex: 1; min-width: 0; height: 100%; display: flex; align-items: center; gap: 6px; padding-left: 8px; color: inherit; text-decoration: none; font-size: 12px; border-radius: 7px; }
    .tab.on a { font-weight: 600; }
    .tab span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .tab button { flex: none; width: 22px; height: 22px; margin: 0 3px; border: 0; border-radius: 5px; background: none; color: inherit; display: grid; place-items: center; cursor: pointer; opacity: 0; }
    .tab:hover button, .tab.on button, .tab button:focus-visible { opacity: 1; }
    .tab button:hover { background: var(--ui-line); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RecordTabs {
  protected readonly ws = inject(Workspace);
  private readonly nav = inject(NavModel);

  protected readonly section = computed(() => {
    const path = this.ws.current();
    const item = this.nav.sectionOf(this.ws.section() ?? path);
    if (!item) return null;
    return { label: item.label, icon: item.icon, ...this.link(this.ws.section() ? this.ws.sectionUrl(item.link) : item.link) };
  });

  constructor() {
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    effect(() => { this.ws.current(); queueMicrotask(() => host.querySelector('.tab.on')?.scrollIntoView?.({ inline: 'nearest', block: 'nearest' })); });
  }

  protected link(url: string): { path: string; query: Record<string, string> } {
    const [path, q = ''] = url.split('#')[0].split('?');
    return { path, query: Object.fromEntries(new URLSearchParams(q)) };
  }

  /** Середня кнопка миші закриває вкладку, як у браузері. */
  protected aux(e: MouseEvent, path: string): void {
    if (e.button === 1) { e.preventDefault(); this.ws.close(path); }
  }
}
