import { DOCUMENT } from '@angular/common';
import { Injectable, computed, effect, inject, signal } from '@angular/core';

export type ThemeChoice = 'light' | 'dark' | 'system';

interface Stored { collapsed?: boolean; closed?: string[]; pinned?: string[]; theme?: ThemeChoice }

const KEY = 'hrm.ui';

/**
 * Налаштування вигляду користувача в цьому браузері: згорнуте меню, згорнуті групи, обрані розділи, тема.
 * Лише ключі розділів, без назв записів: персональних даних тут немає, тож localStorage припустимий.
 */
@Injectable({ providedIn: 'root' })
export class UiPrefs {
  private readonly doc = inject(DOCUMENT);
  private readonly state = signal<Stored>(this.read());
  private readonly systemDark = signal(false);

  readonly collapsed = computed(() => this.state().collapsed ?? false);
  readonly closedGroups = computed<ReadonlySet<string>>(() => new Set(this.state().closed ?? ['settings']));
  readonly pinned = computed<ReadonlySet<string>>(() => new Set(this.state().pinned ?? []));
  readonly theme = computed<ThemeChoice>(() => this.state().theme ?? 'light');

  constructor() {
    const mq = this.doc.defaultView?.matchMedia?.('(prefers-color-scheme: dark)');
    this.systemDark.set(mq?.matches ?? false);
    mq?.addEventListener?.('change', (e) => this.systemDark.set(e.matches));
    effect(() => {
      const t = this.theme();
      const dark = t === 'dark' || (t === 'system' && this.systemDark());
      this.doc.documentElement.dataset['theme'] = dark ? 'dark' : 'light';
    });
  }

  toggleCollapsed(): void { this.patch({ collapsed: !this.collapsed() }); }
  toggleGroup(key: string): void { this.patch({ closed: toggle(this.closedGroups(), key) }); }
  togglePin(key: string): void { this.patch({ pinned: toggle(this.pinned(), key) }); }
  setTheme(theme: ThemeChoice): void { this.patch({ theme }); }

  private patch(p: Stored): void {
    this.state.update((s) => ({ ...s, ...p }));
    try { this.doc.defaultView?.localStorage.setItem(KEY, JSON.stringify(this.state())); } catch { /* сховище недоступне: діє до перезавантаження */ }
  }

  private read(): Stored {
    try {
      const v: unknown = JSON.parse(this.doc.defaultView?.localStorage.getItem(KEY) ?? '{}');
      return v && typeof v === 'object' ? (v as Stored) : {};
    } catch { return {}; }
  }
}

function toggle(set: ReadonlySet<string>, key: string): string[] {
  const next = new Set(set);
  if (!next.delete(key)) next.add(key);
  return [...next];
}
