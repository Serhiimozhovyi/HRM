import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, computed, effect, inject, signal } from '@angular/core';
import { CdkMenu, CdkMenuItem, CdkMenuTrigger } from '@angular/cdk/menu';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiIcon } from 'ui';
import { NavModel } from './nav-model';
import { RecordTab, Workspace } from './workspace';

/** Вужчу вкладку вже не прочитати: решта йде в меню «Ще N». */
const TAB_MIN = 128;
const MORE_WIDTH = 72;

/** Скільки вкладок показати: усі, якщо вміщаються; інакше — з місцем для «Ще N». Активна видима завжди. */
export function visibleTabs(tabs: readonly RecordTab[], current: string, width: number): RecordTab[] {
  if (width <= 0 || tabs.length * TAB_MIN <= width) return [...tabs];
  const n = Math.max(1, Math.floor((width - MORE_WIDTH) / TAB_MIN));
  const shown = tabs.slice(0, n);
  const active = tabs.find((t) => t.path === current);
  if (active && !shown.includes(active)) shown[shown.length - 1] = active;
  return shown;
}

/** Верхня смуга: розділ (повертає в список із тими самими фільтрами) і вкладки відкритих карток. */
@Component({
  selector: 'app-record-tabs',
  imports: [RouterLink, TranslocoPipe, UiIcon, CdkMenu, CdkMenuItem, CdkMenuTrigger],
  template: `
    @if (section(); as s) {
      <a class="sec" [routerLink]="s.path" [queryParams]="s.query" data-test="section-crumb"><ui-icon [name]="s.icon" />{{ s.label }}</a>
    }
    @if (ws.tabs().length) {
      <nav class="tabs" [attr.aria-label]="'nav.tabs.label' | transloco">
        @for (t of shown(); track t.path) {
          @let name = t.title || ('nav.tabs.loading' | transloco);
          <div class="tab" [class.on]="t.path === ws.current()" (auxclick)="aux($event, t.path)" data-test="record-tab">
            <a [routerLink]="link(t.url).path" [queryParams]="link(t.url).query" [attr.title]="name" [attr.aria-current]="t.path === ws.current() ? 'page' : null"><ui-icon [name]="t.icon" [size]="14" /><span>{{ name }}</span></a>
            <button type="button" (click)="ws.close(t.path)" [attr.aria-label]="'nav.tabs.close' | transloco: { title: name }" data-test="record-tab-close"><ui-icon name="x" [size]="13" /></button>
          </div>
        }
        @if (hidden().length) {
          <button type="button" class="more" [cdkMenuTriggerFor]="rest" data-test="record-tabs-more">{{ 'nav.tabs.more' | transloco: { n: hidden().length } }}<ui-icon name="chevron-down" [size]="13" /></button>
        }
      </nav>
    }
    <ng-template #rest>
      <div class="menu" cdkMenu>
        @for (t of hidden(); track t.path) {
          <button type="button" cdkMenuItem (cdkMenuItemTriggered)="go(t.url)" data-test="record-tab-hidden"><ui-icon [name]="t.icon" [size]="14" /><span>{{ t.title || ('nav.tabs.loading' | transloco) }}</span></button>
        }
      </div>
    </ng-template>
  `,
  styles: `
    :host { flex: 1; min-width: 0; display: flex; align-items: center; gap: 10px; }
    .sec { flex: none; display: flex; align-items: center; gap: 7px; font-size: 13px; font-weight: 500; color: var(--ui-ink-2); text-decoration: none; padding: 4px 8px; margin-left: -8px; border-radius: 6px; }
    .sec:hover { background: var(--ui-hover); color: var(--ui-ink); }
    .tabs { flex: 1; min-width: 0; display: flex; gap: 4px; padding-left: 10px; border-left: 1px solid var(--ui-line); }
    .tab { display: flex; align-items: center; flex: 0 1 190px; min-width: 0; height: 30px; border-radius: 7px; color: var(--ui-mute); }
    .tab:hover { background: var(--ui-hover); }
    .tab.on { background: var(--ui-bg-3); color: var(--ui-ink); }
    .tab a { flex: 1; min-width: 0; height: 100%; display: flex; align-items: center; gap: 6px; padding-left: 8px; color: inherit; text-decoration: none; font-size: 12px; border-radius: 7px; }
    .tab.on a { font-weight: 600; }
    .tab span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .tab button { flex: none; width: 22px; height: 22px; margin: 0 3px; border: 0; border-radius: 5px; background: none; color: inherit; display: grid; place-items: center; cursor: pointer; opacity: 0; }
    .tab:hover button, .tab.on button, .tab button:focus-visible { opacity: 1; }
    .tab button:hover { background: var(--ui-line); }
    .more { flex: none; display: flex; align-items: center; gap: 4px; height: 30px; padding: 0 8px; border: 0; border-radius: 7px; background: none; color: var(--ui-mute); font: 500 12px var(--ui-sans); cursor: pointer; }
    .more:hover { background: var(--ui-hover); color: var(--ui-ink); }
    .menu { min-width: 220px; max-width: 360px; padding: 4px; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); box-shadow: var(--ui-shadow-pop); display: flex; flex-direction: column; }
    .menu button { display: flex; align-items: center; gap: 8px; padding: 7px 10px; border: 0; border-radius: 6px; background: none; color: var(--ui-ink); font: 13px var(--ui-sans); text-align: left; cursor: pointer; }
    .menu button:hover, .menu button:focus-visible { background: var(--ui-hover); }
    .menu span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RecordTabs {
  protected readonly ws = inject(Workspace);
  private readonly nav = inject(NavModel);
  private readonly router = inject(Router);

  protected readonly section = computed(() => {
    const path = this.ws.current();
    const item = this.nav.sectionOf(this.ws.section() ?? path);
    if (!item) return null;
    return { label: item.label, icon: item.icon, ...this.link(this.ws.section() ? this.ws.sectionUrl(item.link) : item.link) };
  });

  private readonly width = signal(0);
  protected readonly shown = computed(() => visibleTabs(this.ws.tabs(), this.ws.current(), this.width()));
  protected readonly hidden = computed(() => { const s = this.shown(); return this.ws.tabs().filter((t) => !s.includes(t)); });

  constructor() {
    const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
    // Ширина смуги вкладок: хост мінус назва розділу (вона не стискається).
    const measure = () => this.width.set(Math.max(0, host.clientWidth - ((host.querySelector('.sec') as HTMLElement | null)?.offsetWidth ?? 0) - 24));
    effect(() => { this.section(); this.ws.tabs(); queueMicrotask(measure); });
    if (typeof ResizeObserver !== 'undefined') {
      const ro = new ResizeObserver(measure);
      ro.observe(host);
      inject(DestroyRef).onDestroy(() => ro.disconnect());
    }
  }

  protected go(url: string): void { void this.router.navigateByUrl(url); }

  protected link(url: string): { path: string; query: Record<string, string> } {
    const [path, q = ''] = url.split('#')[0].split('?');
    return { path, query: Object.fromEntries(new URLSearchParams(q)) };
  }

  /** Середня кнопка миші закриває вкладку, як у браузері. */
  protected aux(e: MouseEvent, path: string): void {
    if (e.button === 1) { e.preventDefault(); this.ws.close(path); }
  }
}
