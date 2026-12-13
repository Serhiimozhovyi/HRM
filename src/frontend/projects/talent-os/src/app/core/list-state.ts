import { DestroyRef, ElementRef, Injectable, Injector, afterNextRender, inject, signal } from '@angular/core';
import { ActivatedRoute, ParamMap, Params, Router } from '@angular/router';

/** Параметр адреси: скільки сторінок («Показати ще») було завантажено в списку. */
const PAGES = 'pg';
/** Параметри, що не належать стану списку (бічна панель відкривається поверх нього). */
const TRANSIENT = ['peek'];
/** Параметри кількості сторінок усіх списків (у фокусній перевірці не враховуються). */
const PAGE_PARAMS = [PAGES, 't_pg'];

const canonical = (p: Params): string =>
  Object.keys(p).filter((k) => !PAGE_PARAMS.includes(k) && !TRANSIENT.includes(k) && p[k] != null && p[k] !== '').sort().map((k) => `${k}=${p[k]}`).join('&');

interface Opened { query: Params; rowId: string | null }

/**
 * Пам'ять списків у межах вкладки: що відкривали з кожного списку (стан адреси й рядок). Потрібна, щоб «Назад» і хлібні крихти
 * картки повертали у список із тим самим станом, а фокус — на рядок, який відкривали. Перезавантаження сторінки пам'ять скидає
 * (фільтри лишаються в адресі, фокус — ні).
 */
@Injectable({ providedIn: 'root' })
export class ListMemory {
  private readonly map = new Map<string, Opened>();
  private readonly texts = new Map<string, string>();

  /**
   * Текстові поля, що можуть містити персональні дані (пошук за ПІБ, email, телефоном): лише в пам'яті вкладки, в адресу
   * (історію, журнали проксі) не потрапляють.
   */
  text(key: string, name: string): string { return this.texts.get(`${key}:${name}`) ?? ''; }
  setText(key: string, name: string, value: string): void { this.texts.set(`${key}:${name}`, value); }

  remember(key: string, query: Params, rowId: string | null): void { this.map.set(key, { query, rowId }); }

  /** Параметри адреси списку для посилання «назад до списку» у картці (`[queryParams]`). */
  params(key: string): Params {
    const q = { ...(this.map.get(key)?.query ?? {}) };
    for (const t of TRANSIENT) delete q[t];
    return q;
  }

  /** Рядок, що чекає на фокус, якщо список відкрито з тим самим станом адреси; видається один раз. */
  take(key: string, current: Params): string | null {
    const o = this.map.get(key);
    if (!o?.rowId || canonical(o.query) !== canonical(current)) return null;
    this.map.set(key, { ...o, rowId: null });
    return o.rowId;
  }
}

/**
 * Стан робочого списку в адресі (`?status=…&q=…&pg=3`) — спільний помічник для списків HR. Стан читається з адреси при створенні
 * (тож «Назад» із картки чи перехід за посиланням відновлює фільтри, пошук і довжину списку), змінюється через {@link set}
 * (адреса оновлюється без запису в історію), а після повернення з картки фокус ставиться на рядок, який відкривали
 * (`[data-row]` таблиці `ui-data-table` з `rowKey`, або власний `[data-row]`).
 *
 * Пагінація keyset: курсори в адресі не тримаємо, а лише кількість завантажених сторінок (`pg`); після відновлення список
 * сам дочитує потрібну кількість сторінок (див. {@link pageLoaded}).
 */
export class ListState {
  private readonly router = inject(Router);
  private readonly memory = inject(ListMemory);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly route = inject(ActivatedRoute);
  private readonly initial: ParamMap = this.route.snapshot.queryParamMap;
  /** Шлях списку на момент створення: після виходу з нього (чи знищення хоста) адреса вже не наша. */
  private readonly path = '/' + (this.route.snapshot.pathFromRoot ?? []).flatMap((r) => r.url).map((s) => s.path).join('/');
  private destroyed = false;
  private off = false;
  private focusDone = false;
  private readonly _values = signal<Record<string, string>>({});
  private restoreTo: number;
  private loaded = 0;
  private pending: Params | null = null;
  private inflight = 0;

  /**
   * @param pgParam назва параметра довжини списку: вкладним спискам однієї сторінки потрібні різні (`pg`, `t_pg`).
   */
  constructor(readonly key: string, private readonly defaults: Record<string, string> = {}, private readonly pgParam = PAGES) {
    inject(DestroyRef).onDestroy(() => { this.destroyed = true; });
    const v: Record<string, string> = {};
    for (const k of new Set([...Object.keys(defaults), ...this.initial.keys])) {
      if (PAGE_PARAMS.includes(k) || TRANSIENT.includes(k)) continue;
      v[k] = this.initial.get(k) ?? defaults[k] ?? '';
    }
    this._values.set(v);
    this.restoreTo = Math.min(50, Math.max(1, Number(this.initial.get(pgParam)) || 1));
  }

  /** Значення параметра (реактивне); `''`, якщо не задано. */
  v(name: string): string { return this.off ? (this.defaults[name] ?? '') : (this._values()[name] ?? this.defaults[name] ?? ''); }

  /** Вимикає читання й запис адреси (список із фіксованими вхідними параметрами, напр. група помилок): лишається лише пам'ять фокуса. */
  disable(): void { this.off = true; this.restoreTo = 1; }
  flag(name: string): boolean { return this.v(name) === '1'; }

  /** Змінює параметри (`''`/`null`/значення за замовчуванням прибирають параметр з адреси); список після цього починається з першої сторінки. */
  set(patch: Record<string, string | boolean | null | undefined>): Promise<void> {
    const norm: Record<string, string> = {};
    for (const [k, raw] of Object.entries(patch)) norm[k] = raw === true ? '1' : raw === false || raw == null ? '' : String(raw);
    this._values.update((v) => ({ ...v, ...norm }));
    this.restoreTo = 1;
    return this.write({ ...Object.fromEntries(Object.keys(norm).map((k) => [k, norm[k] === (this.defaults[k] ?? '') ? null : norm[k]])), [this.pgParam]: null });
  }

  /**
   * Викликати після кожної успішної відповіді сторінки. `true` — потрібно одразу дочитати наступну сторінку (відновлення довжини
   * списку з адреси). Коли відновлення завершено, оновлює `pg` в адресі й ставить фокус на рядок, який відкривали.
   */
  pageLoaded(reset: boolean, hasMore: boolean): boolean {
    this.loaded = reset ? 1 : this.loaded + 1;
    if (this.loaded < this.restoreTo && hasMore) return true;
    this.restoreTo = 1;
    void this.write({ [this.pgParam]: this.loaded > 1 ? String(this.loaded) : null });
    this.restoreFocus();
    return false;
  }

  /** Рядок відкривається (перехід у картку чи панель): запам'ятовуємо стан списку й рядок. Викликати до переходу. */
  opened(rowId: string, panel = false): void {
    // панельні списки (швидка картка поверх списку) самі повертають фокус при закритті панелі: рядок для відновлення не лишаємо
    this.memory.remember(this.key, this.snapshot(), panel ? null : rowId);
  }

  /** Текстове поле з персональними даними (пошук): лише в пам'яті вкладки, не в адресі (див. ListMemory.text). */
  text(name: string): string { return this.memory.text(this.key, name); }
  setText(name: string, value: string): void { this.memory.setText(this.key, name, value); }

  /** Параметри для посилання «до списку» (див. {@link ListMemory.params}). */
  crumb(): Params { return this.memory.params(this.key); }

  /** Фокус на рядок, який відкривали (якщо він у списку): також прокручує до нього. */
  restoreFocus(): void {
    // лише на першому завантаженні після створення списку: перечитування (realtime, зміна в панелі) фокус не краде
    if (this.focusDone) return;
    this.focusDone = true;
    const id = this.memory.take(this.key, this.snapshot());
    if (!id) return;
    afterNextRender(() => {
      const root = this.host.nativeElement;
      const rows = Array.from(root.querySelectorAll<HTMLElement>('[data-row]'));
      (rows.find((e) => e.dataset['row'] === id) ?? null)?.focus();
    }, { injector: this.injector });
  }

  /** Параметри адреси з урахуванням записів, що ще не завершили навігацію (щоб послідовні `set` не затирали один одного). */
  private snapshot(): Params { return this.pending ?? this.router.parseUrl(this.router.url).queryParams; }

  private write(patch: Record<string, string | null>): Promise<void> {
    if (this.off || this.destroyed) return Promise.resolve();
    const tree = this.router.parseUrl(this.router.url);
    const here = '/' + (tree.root.children['primary']?.segments ?? []).map((s) => s.path).join('/');
    if (here !== this.path && !here.startsWith(this.path === '/' ? '/' : this.path + '/')) return Promise.resolve();
    const q: Params = { ...this.snapshot() };
    let changed = false;
    for (const [k, val] of Object.entries(patch)) {
      if (val == null || val === '') { if (k in q) { delete q[k]; changed = true; } }
      else if (q[k] !== val) { q[k] = val; changed = true; }
    }
    if (!changed) return Promise.resolve();
    tree.queryParams = q;
    this.pending = q;
    this.inflight++;
    return this.router.navigateByUrl(tree, { replaceUrl: true }).then(() => undefined).finally(() => { if (--this.inflight === 0) this.pending = null; });
  }
}

/** Створює стан списку (викликати в контексті ін'єкції, у полі компонента). */
export function listState(key: string, defaults: Record<string, string> = {}, pgParam = PAGES): ListState {
  return new ListState(key, defaults, pgParam);
}
