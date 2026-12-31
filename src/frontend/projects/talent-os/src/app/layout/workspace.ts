import { Injectable, computed, inject, signal } from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { Router } from '@angular/router';
import type { UiIconName } from 'ui';
import { AuthService } from '../core/auth/auth.service';

/** Відкрита картка запису (вакансія, найм, справа…): вкладка вгорі й рядок «Недавнє» в пошуку. */
export interface RecordTab { path: string; url: string; title: string; icon: UiIconName }

interface RecordKind { re: RegExp; icon: UiIconName; section: string }

const ID = '[0-9a-f]{8}-[0-9a-f-]{27}';
const kind = (prefix: string, icon: UiIconName, section = prefix): RecordKind => ({ re: new RegExp(`^${prefix}/${ID}$`, 'i'), icon, section });

/**
 * Які сторінки — картки записів. Психологічної служби, військового обліку, ветеранів і «Підтримки» тут свідомо немає:
 * назви їхніх карток не зберігаємо ніде, навіть у пам'яті вкладки браузера.
 */
const KINDS: readonly RecordKind[] = [
  kind('/recruiting/vacancies', 'briefcase'),
  kind('/recruiting/applications', 'user-check', '/recruiting/candidates'),
  kind('/recruiting/candidates', 'users'),
  kind('/people', 'user-check'),
  kind('/recruiting/requisitions', 'file-pen'),
  kind('/recruiting/offers', 'file-check', '/manager/inbox'),
  kind('/onboarding/templates', 'layout-template'),
  kind('/onboarding', 'user-plus'),
  kind('/offboarding', 'user-minus'),
  kind('/hr-requests', 'clipboard-list'),
  kind('/hr-control/tasks', 'timer', '/hr-control'),
  kind('/portal/questionnaires', 'clipboard-check'),
  kind('/security/questionnaires', 'shield'),
  kind('/development/assessments', 'star'),
];

/** Розділи, з яких заголовок сторінки не потрапляє навіть у назву вкладки браузера (може містити ім'я). */
const PRIVATE = ['/psych', '/care', '/military', '/veterans', '/development/reserve'];

const MAX_TABS = 8;
const MAX_RECENT = 12;
const KEY = 'hrm.workspace';

export const pathOf = (url: string): string => url.split(/[?#]/)[0];
export const isPrivate = (path: string): boolean => PRIVATE.some((p) => path === p || path.startsWith(`${p}/`));
export const recordKind = (path: string): RecordKind | null => KINDS.find((k) => k.re.test(path)) ?? null;

/**
 * Робочий простір: відкриті картки вкладками й недавні записи. Зберігається в sessionStorage (живе до закриття вкладки
 * браузера, стирається при виході й для іншого користувача), бо назви карток містять імена.
 */
@Injectable({ providedIn: 'root' })
export class Workspace {
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly storage = inject(DOCUMENT).defaultView?.sessionStorage;

  readonly tabs = signal<RecordTab[]>([]);
  readonly recent = signal<RecordTab[]>([]);
  readonly current = signal('/');
  /** Остання адреса кожного розділу-списку (з фільтрами): крихта вгорі повертає в той самий стан списку. */
  private readonly sectionUrls = new Map<string, string>();
  readonly section = computed(() => recordKind(this.current())?.section ?? null);

  constructor() {
    try {
      const s = JSON.parse(this.storage?.getItem(KEY) ?? 'null') as { user: string; tabs: RecordTab[]; recent: RecordTab[] } | null;
      if (s && s.user === this.user()) { this.tabs.set(s.tabs); this.recent.set(s.recent); }
    } catch { /* пошкоджений запис: починаємо з порожнього */ }
  }

  /** Після переходу: картка стає вкладкою, список запам'ятовує свою адресу. */
  visited(url: string): void {
    const path = pathOf(url);
    this.current.set(path);
    const k = recordKind(path);
    if (!k) { this.sectionUrls.set(path, url); return; }
    const known = this.tabs().find((t) => t.path === path);
    if (known) this.tabs.update((l) => l.map((t) => (t === known ? { ...t, url } : t)));
    else this.tabs.update((l) => [...l, { path, url, title: '', icon: k.icon }].slice(-MAX_TABS));
    this.save();
  }

  /** Назва картки відома, щойно сторінка показала заголовок. */
  titled(path: string, title: string): void {
    const tab = this.tabs().find((t) => t.path === path);
    if (!tab || !title) return;
    const named = { ...tab, title };
    if (tab.title !== title) this.tabs.update((l) => l.map((t) => (t.path === path ? named : t)));
    if (this.recent()[0]?.path !== path || this.recent()[0].title !== title) {
      this.recent.update((l) => [named, ...l.filter((t) => t.path !== path)].slice(0, MAX_RECENT));
    }
    this.save();
  }

  /** Закриває вкладку; якщо вона відкрита, переходить на сусідню, а без сусідів — у список розділу. */
  close(path: string): void {
    const list = this.tabs();
    const i = list.findIndex((t) => t.path === path);
    if (i < 0) return;
    const rest = list.filter((t) => t.path !== path);
    this.tabs.set(rest);
    this.save();
    if (this.current() !== path) return;
    const next = rest[Math.min(i, rest.length - 1)];
    void this.router.navigateByUrl(next ? next.url : this.sectionUrl(recordKind(path)?.section ?? '/'));
  }

  closeOthers(path: string): void { this.tabs.update((l) => l.filter((t) => t.path === path)); this.save(); }

  sectionUrl(section: string): string { return this.sectionUrls.get(section) ?? section; }

  /** Вихід: назви карток не лишаються в браузері. */
  clear(): void {
    this.tabs.set([]);
    this.recent.set([]);
    this.storage?.removeItem(KEY);
  }

  private user(): string { return this.auth.user()?.name ?? ''; }

  private save(): void {
    try { this.storage?.setItem(KEY, JSON.stringify({ user: this.user(), tabs: this.tabs(), recent: this.recent() })); } catch { /* без збереження */ }
  }
}
