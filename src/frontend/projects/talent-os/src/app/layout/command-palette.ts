import { A11yModule } from '@angular/cdk/a11y';
import { ChangeDetectionStrategy, Component, ElementRef, Injector, OnInit, afterNextRender, computed, effect, inject, input, output, signal, viewChild } from '@angular/core';
import { toObservable, takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiIcon } from 'ui';
import { combineLatest, map, of, startWith, switchMap, timer } from 'rxjs';
import { Hotkeys } from './hotkeys';
import { matches } from './keyboard-layout';
import { GO_KEYS, NavModel } from './nav-model';
import { PaletteGroup, PaletteItem, PaletteSearch } from './palette-search';
import { Workspace } from './workspace';

const DEBOUNCE_MS = 180;
const MIN_REMOTE = 2;

/**
 * Пошук і команди (Ctrl/⌘+K): без запиту — недавні картки, «Створити» й розділи; із запитом — ще й записи із сервера.
 * Combobox зі списком: фокус завжди в полі, стрілки рухають вибір, Enter відкриває, Ctrl+Enter — у новій вкладці браузера.
 */
@Component({
  selector: 'app-command-palette',
  imports: [A11yModule, UiIcon, TranslocoPipe],
  template: `
    <div class="scrim" role="presentation" (click)="closed.emit()"></div>
    <section class="box" role="dialog" aria-modal="true" [attr.aria-label]="'palette.title' | transloco" cdkTrapFocus [cdkTrapFocusAutoCapture]="true" (keydown)="key($event)" data-test="palette">
      <div class="q">
        <ui-icon name="search" />
        <input #box type="text" role="combobox" aria-expanded="true" aria-controls="palette-list" aria-autocomplete="list" autocomplete="off" spellcheck="false"
               [attr.aria-activedescendant]="active() ? 'pal-' + active()!.id : null" [attr.aria-label]="'palette.title' | transloco"
               [placeholder]="(createOnly() ? 'palette.createPlaceholder' : 'palette.placeholder') | transloco" [value]="query()" (input)="query.set(box.value)" data-test="palette-input" />
        <kbd class="ui-kbd">Esc</kbd>
      </div>
      <div class="list" id="palette-list" role="listbox" [attr.aria-label]="'palette.title' | transloco" #list>
        @for (g of groups(); track g.key) {
          <div role="group" [attr.aria-label]="'palette.groups.' + g.key | transloco">
            <div class="gh" role="presentation">{{ 'palette.groups.' + g.key | transloco }}</div>
            @if (g.items === null) { <p class="note">{{ 'palette.searching' | transloco }}</p> }
            @if (g.failed) { <p class="note bad">{{ 'palette.failed' | transloco: { group: ('palette.groups.' + g.key | transloco) } }}</p> }
            @for (i of g.items ?? []; track i.id) {
              <a class="it" role="option" tabindex="-1" [id]="'pal-' + i.id" [href]="i.url" [class.on]="active()?.id === i.id" [attr.aria-selected]="active()?.id === i.id"
                 (mousemove)="activeId.set(i.id)" (click)="click($event, i)" data-test="palette-item">
                <ui-icon [name]="i.icon" /><span class="lb">{{ i.label }}</span>
                @if (i.hint) { <span class="hint">{{ i.hint }}</span> }
                @if (i.keys) { <span class="keys">@for (k of i.keys; track $index) { <kbd class="ui-kbd">{{ k }}</kbd> }</span> }
              </a>
            }
          </div>
        }
        @if (nothing()) {
          <div class="none" data-test="palette-none"><strong>{{ 'palette.none' | transloco: { query: query().trim() } }}</strong><p>{{ 'palette.noneHint' | transloco }}</p></div>
        }
      </div>
      <div class="ft" aria-hidden="true">
        <span><kbd class="ui-kbd">↑</kbd><kbd class="ui-kbd">↓</kbd> {{ 'palette.move' | transloco }}</span>
        <span><kbd class="ui-kbd">Enter</kbd> {{ 'palette.openHint' | transloco }}</span>
        <span><kbd class="ui-kbd">Ctrl</kbd><kbd class="ui-kbd">Enter</kbd> {{ 'palette.newTab' | transloco }}</span>
      </div>
      <span class="ui-sr-only" aria-live="polite">{{ 'palette.found' | transloco: { count: flat().length } }}</span>
    </section>
  `,
  styles: `
    :host { position: fixed; inset: 0; z-index: 60; display: flex; justify-content: center; align-items: flex-start; padding-top: 12vh; }
    .scrim { position: absolute; inset: 0; background: var(--ui-scrim-soft); }
    .box { position: relative; width: 640px; max-height: 70vh; display: flex; flex-direction: column; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); box-shadow: var(--ui-shadow-pop); overflow: hidden; animation: pal-in 0.12s ease-out; }
    .q { display: flex; align-items: center; gap: 10px; padding: 0 14px; border-bottom: 1px solid var(--ui-line); color: var(--ui-mute); }
    .q input { flex: 1; min-width: 0; height: 48px; border: 0; padding: 0; font-size: 15px; background: none; }
    .q input:focus-visible { box-shadow: none; }
    .list { flex: 1; min-height: 0; overflow: auto; padding: 6px; }
    .gh { padding: 8px 8px 4px; font-size: 12px; color: var(--ui-mute); }
    .it { display: flex; align-items: center; gap: 10px; min-height: 36px; padding: 4px 8px; border-radius: 7px; color: var(--ui-ink); text-decoration: none; font-size: 13px; }
    .it ui-icon { color: var(--ui-mute); }
    .it.on { background: var(--ui-acc-2); }
    .lb { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .hint { flex: 1; min-width: 60px; text-align: right; font-size: 12px; color: var(--ui-mute); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
    .keys { margin-left: auto; display: flex; gap: 3px; }
    .note { padding: 4px 8px 8px; font-size: 13px; color: var(--ui-mute); } .note.bad { color: var(--ui-bad); }
    .none { padding: 28px 16px; text-align: center; font-size: 13px; } .none p { margin-top: 4px; color: var(--ui-mute); }
    .ft { display: flex; gap: 18px; padding: 8px 14px; border-top: 1px solid var(--ui-line); font-size: 12px; color: var(--ui-mute); }
    .ft span { display: inline-flex; align-items: center; gap: 4px; }
    @keyframes pal-in { from { opacity: 0; transform: translateY(-6px); } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CommandPalette implements OnInit {
  private readonly router = inject(Router);
  private readonly nav = inject(NavModel);
  private readonly search = inject(PaletteSearch);
  private readonly workspace = inject(Workspace);

  /** Лише дії «Створити» (клавіша C). */
  readonly createOnly = input(false);
  readonly closed = output<void>();

  protected readonly query = signal('');
  protected readonly activeId = signal<string | null>(null);
  private readonly remote = signal<{ query: string; groups: PaletteGroup[] }>({ query: '', groups: [] });
  private readonly list = viewChild.required<ElementRef<HTMLElement>>('list');

  /** Дії, розділи й недавнє — з пам'яті, миттєво. */
  private readonly local = computed<PaletteGroup[]>(() => {
    const q = this.query().trim();
    const fit = (items: PaletteItem[]) => (q ? items.filter((i) => matches(`${i.label} ${i.hint ?? ''}`, q)) : items);
    const create: PaletteGroup = { key: 'create', items: fit(this.nav.create().map((a) => ({ id: `n-${a.key}`, label: a.label, icon: a.icon, url: a.link }))) };
    if (this.createOnly()) return [create];
    const here = this.workspace.current();
    const recent = this.workspace.recent().filter((r) => r.path !== here).map((r): PaletteItem => ({
      id: `r-${r.path.split('/').at(-1)}`, label: r.title, icon: r.icon, url: r.url, hint: this.nav.sectionOf(r.path)?.label,
    }));
    const sections = this.nav.items().map((i): PaletteItem => ({
      id: `s-${i.key}`, label: i.label, icon: i.icon, url: i.link, keys: i.key && GO_KEYS[i.key] ? ['G', GO_KEYS[i.key].slice(3)] : undefined,
    }));
    return [{ key: 'recent', items: fit(recent).slice(0, q ? 4 : 5) }, create, { key: 'sections', items: fit(sections) }];
  });

  protected readonly groups = computed<PaletteGroup[]>(() => {
    const [recent, ...rest] = this.local();
    const q = this.query().trim();
    if (this.createOnly() || q.length < MIN_REMOTE) return this.local().filter((g) => g.items?.length);
    const r = this.remote();
    const seen = new Set((recent.items ?? []).map((i) => i.url.split('?')[0]));
    const found = r.groups.map((g) => (g.items ? { ...g, items: g.items.filter((i) => !seen.has(i.url)) } : g));
    return [recent, ...found, ...rest].filter((g) => g.items === null || g.failed || g.items.length);
  });

  protected readonly flat = computed(() => this.groups().flatMap((g) => g.items ?? []));
  protected readonly active = computed(() => this.flat().find((i) => i.id === this.activeId()) ?? this.flat()[0] ?? null);
  protected readonly nothing = computed(() => this.query().trim() !== '' && this.groups().length === 0);

  private readonly keys = inject(Hotkeys);
  private readonly injector = inject(Injector);
  private readonly box = viewChild.required<ElementRef<HTMLInputElement>>('box');

  constructor() {
    effect(() => { this.query(); this.activeId.set(null); });
    toObservable(this.query).pipe(
      map((q) => q.trim()),
      switchMap((q) => {
        if (this.createOnly() || q.length < MIN_REMOTE) return of({ query: q, groups: [] as PaletteGroup[] });
        // Попередні результати лишаються до нових, щоб список не блимав на кожній літері.
        return timer(DEBOUNCE_MS).pipe(switchMap(() => {
          const sources = this.search.sources(q);
          if (!sources.length) return of({ query: q, groups: [] as PaletteGroup[] });
          const before = this.remote().groups;
          return combineLatest(sources.map((s, i) => s.pipe(startWith(before[i] ?? { key: 'candidates', items: null }))))
            .pipe(map((groups) => ({ query: q, groups: groups.filter((g, i) => groups.findIndex((x) => x.key === g.key) === i) })));
        }));
      }),
      takeUntilDestroyed(),
    ).subscribe((r) => this.remote.set(r));
  }

  ngOnInit(): void {
    this.search.reset();
    afterNextRender(() => {
      this.box().nativeElement.focus();
      const typed = this.keys.takeTyped();
      if (typed) this.query.set(typed);
    }, { injector: this.injector });
  }

  protected key(e: KeyboardEvent): void {
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); this.closed.emit(); return; }
    const items = this.flat();
    const i = items.findIndex((x) => x.id === this.active()?.id);
    const go = (n: number) => {
      e.preventDefault();
      const next = items[(n + items.length) % items.length];
      if (!next) return;
      this.activeId.set(next.id);
      this.list().nativeElement.querySelector(`#pal-${CSS.escape(next.id)}`)?.scrollIntoView?.({ block: 'nearest' });
    };
    if (e.key === 'ArrowDown') go(i + 1);
    else if (e.key === 'ArrowUp') go(i - 1);
    else if (e.key === 'Enter') { const a = this.active(); if (a) { e.preventDefault(); this.open(a, e.ctrlKey || e.metaKey); } }
  }

  protected click(e: MouseEvent, item: PaletteItem): void {
    if (e.ctrlKey || e.metaKey || e.shiftKey || e.button !== 0) return;
    e.preventDefault();
    this.open(item, false);
  }

  private open(item: PaletteItem, newTab: boolean): void {
    if (newTab) { window.open(item.url, '_blank', 'noopener'); return; }
    item.before?.();
    this.closed.emit();
    void this.router.navigateByUrl(item.url);
  }
}
